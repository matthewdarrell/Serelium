"""AWS operations for budgetops. Docker and git are injected so tests do not run them."""

from __future__ import annotations

import base64
import json
import logging
import subprocess
import time
from collections.abc import Callable, Iterator, Sequence
from dataclasses import dataclass, field
from datetime import datetime, timedelta, timezone

import boto3

from budgetops.names import (
    APP_SECRET,
    ECR_REPOSITORY,
    JSON_KEYS,
    assert_cluster,
    db_instance,
    log_group,
    migrate_family,
    secret_id,
    service_name,
    target_group,
    web_family,
)

logger = logging.getLogger("budgetops")

Runner = Callable[..., subprocess.CompletedProcess[str]]
Sleep = Callable[[float], None]


@dataclass
class DeployResult:
    steps: list[str] = field(default_factory=list)
    migrate_exit_code: int | None = None
    updated: bool = False


def session_for(profile: str | None, region: str) -> boto3.Session:
    kwargs: dict[str, str] = {"region_name": region}
    if profile:
        kwargs["profile_name"] = profile
    return boto3.Session(**kwargs)


def default_runner(
    args: Sequence[str],
    input_text: str | None = None,
) -> subprocess.CompletedProcess[str]:
    """Run a command. ``input_text`` is stdin and is never written to a log."""

    result = subprocess.run(
        list(args),
        input=input_text,
        text=True,
        capture_output=True,
        check=False,
    )
    if result.returncode != 0:
        detail = (result.stderr or "").strip()
        raise RuntimeError(f"command failed ({result.returncode}): {args[0]} {detail}".rstrip())
    return result


def git_sha() -> str:
    result = subprocess.run(
        ["git", "rev-parse", "HEAD"],
        capture_output=True,
        text=True,
        check=False,
    )
    if result.returncode != 0:
        raise RuntimeError("git rev-parse HEAD failed")
    return result.stdout.strip()


def status(env: str, session: boto3.Session, *, cluster: str | None = None) -> dict[str, object]:
    resolved = assert_cluster(env, cluster)
    ecs = session.client("ecs")
    svc = _one_service(ecs, resolved, service_name(env))
    task_def = svc.get("taskDefinition", "")
    revision = str(task_def).rsplit(":", 1)[-1] if task_def else ""
    elbv2 = session.client("elbv2")
    health = elbv2.describe_target_health(TargetGroupArn=_target_group_arn(elbv2, env))
    descriptions = health.get("TargetHealthDescriptions", [])
    healthy = sum(1 for item in descriptions if item.get("TargetHealth", {}).get("State") == "healthy")
    db = session.client("rds").describe_db_instances(DBInstanceIdentifier=db_instance(env))
    instance = db["DBInstances"][0]
    return {
        "cluster": resolved,
        "service": service_name(env),
        "desired": svc.get("desiredCount", 0),
        "running": svc.get("runningCount", 0),
        "task_definition": task_def,
        "revision": revision,
        "healthy_targets": healthy,
        "target_count": len(descriptions),
        "rds_status": instance.get("DBInstanceStatus", ""),
        "rds_identifier": db_instance(env),
    }


def format_status(info: dict[str, object]) -> str:
    lines = [
        f"cluster: {info['cluster']}",
        f"service: {info['service']}",
        f"desired: {info['desired']}",
        f"running: {info['running']}",
        f"revision: {info['revision']}",
        f"task_definition: {info['task_definition']}",
        f"healthy_targets: {info['healthy_targets']}/{info['target_count']}",
        f"rds: {info['rds_identifier']} {info['rds_status']}",
    ]
    return "\n".join(lines)


def deploy(
    env: str,
    session: boto3.Session,
    *,
    cluster: str | None = None,
    runner: Runner | None = None,
    sha: Callable[[], str] | None = None,
    context: str = ".",
    sleep: Sleep = time.sleep,
    timeout: float = 900,
) -> DeployResult:
    resolved = assert_cluster(env, cluster)
    run = runner or default_runner
    image_tag = sha() if sha is not None else git_sha()
    result = DeployResult()

    local_tag = f"budget-app:{image_tag}"
    run(["docker", "build", "-f", "Dockerfile.saas", "-t", local_tag, context])

    ecr = session.client("ecr")
    auth = ecr.get_authorization_token()["authorizationData"][0]
    user, password = base64.b64decode(auth["authorizationToken"]).decode("utf-8").split(":", 1)
    endpoint = auth["proxyEndpoint"]
    # Password is stdin only. It is not an argument and it is not logged.
    run(["docker", "login", "--username", user, "--password-stdin", endpoint], input_text=password)

    account = session.client("sts").get_caller_identity()["Account"]
    region = session.region_name or "us-east-1"
    remote = f"{account}.dkr.ecr.{region}.amazonaws.com/{ECR_REPOSITORY}:{image_tag}"
    run(["docker", "tag", local_tag, remote])
    run(["docker", "push", remote])
    result.steps.append("push")
    logger.info("pushed %s", remote)

    ecs = session.client("ecs")
    _register_image(ecs, migrate_family(env), remote, "migrate")
    network = _service_network(ecs, resolved, service_name(env))
    started = ecs.run_task(
        cluster=resolved,
        taskDefinition=migrate_family(env),
        launchType="FARGATE",
        networkConfiguration=network,
        count=1,
    )
    failures = started.get("failures") or []
    if failures or not started.get("tasks"):
        raise SystemExit(f"migrate task failed to start: {failures}")
    task_arn = started["tasks"][0]["taskArn"]
    result.steps.append("run_migrate_task")

    exit_code = _wait_exit(ecs, resolved, task_arn, sleep=sleep, timeout=timeout)
    result.migrate_exit_code = exit_code
    result.steps.append("wait_migrate")
    logger.info("migrate task %s exited %s", task_arn, exit_code)
    if exit_code != 0:
        return result

    _register_image(ecs, web_family(env), remote, "web")
    ecs.update_service(
        cluster=resolved,
        service=service_name(env),
        taskDefinition=web_family(env),
    )
    result.steps.append("update_service")
    _wait_steady(session, env, resolved, sleep=sleep, timeout=timeout)
    result.steps.append("wait_stable")
    result.updated = True
    return result


def rollback(
    env: str,
    session: boto3.Session,
    *,
    cluster: str | None = None,
    sleep: Sleep = time.sleep,
    timeout: float = 900,
) -> str:
    resolved = assert_cluster(env, cluster)
    ecs = session.client("ecs")
    svc = _one_service(ecs, resolved, service_name(env))
    family, revision = _split_task_definition(str(svc["taskDefinition"]))
    if revision <= 1:
        raise SystemExit(f"{family} has no previous revision")
    previous = f"{family}:{revision - 1}"
    ecs.update_service(
        cluster=resolved,
        service=service_name(env),
        taskDefinition=previous,
    )
    _wait_steady(session, env, resolved, sleep=sleep, timeout=timeout)
    logger.info("rolled %s back to %s", service_name(env), previous)
    return previous


def iter_log_events(
    env: str,
    session: boto3.Session,
    *,
    since: str = "1h",
    follow: bool = False,
    cluster: str | None = None,
    sleep: Sleep = time.sleep,
    max_polls: int | None = None,
    now: datetime | None = None,
) -> Iterator[list[dict[str, object]]]:
    assert_cluster(env, cluster)
    start = _parse_since(since, now=now)
    client = session.client("logs")
    group = log_group(env)
    seen: set[str] = set()
    polls = 0
    while True:
        response = client.filter_log_events(
            logGroupName=group,
            startTime=int(start.timestamp() * 1000),
        )
        fresh: list[dict[str, object]] = []
        for event in response.get("events", []):
            event_id = str(event.get("eventId", ""))
            if event_id in seen:
                continue
            seen.add(event_id)
            fresh.append(event)
        yield fresh
        polls += 1
        if not follow:
            return
        if max_polls is not None and polls >= max_polls:
            return
        sleep(2)


def db_snapshot(
    env: str,
    session: boto3.Session,
    *,
    cluster: str | None = None,
    now: datetime | None = None,
) -> str:
    assert_cluster(env, cluster)
    stamp = (now or datetime.now(timezone.utc)).strftime("%Y%m%d%H%M%S")
    snapshot_id = f"budget-{env}-manual-{stamp}"
    session.client("rds").create_db_snapshot(
        DBInstanceIdentifier=db_instance(env),
        DBSnapshotIdentifier=snapshot_id,
    )
    logger.info("created snapshot %s", snapshot_id)
    return snapshot_id


def list_snapshots(env: str, session: boto3.Session, *, cluster: str | None = None) -> list[dict[str, object]]:
    assert_cluster(env, cluster)
    response = session.client("rds").describe_db_snapshots(DBInstanceIdentifier=db_instance(env))
    return list(response.get("DBSnapshots", []))


def set_secret(
    env: str,
    session: boto3.Session,
    name: str,
    value: str,
    *,
    redeploy: bool = False,
    cluster: str | None = None,
) -> None:
    """Put a secret value. The value is not logged, printed, or placed in an error string.

    ``app`` replaces the whole JSON document. The operator role cannot read the
    current value, so this does not merge keys. The four individual names still
    overwrite one full-profile container.
    """

    resolved = assert_cluster(env, cluster)
    if value == "":
        raise SystemExit("secret value is empty")
    payload = _normalize_secret(name, value)
    secret = secret_id(env, name)
    session.client("secretsmanager").put_secret_value(SecretId=secret, SecretString=payload)
    logger.info("updated secret %s", secret)
    if redeploy:
        session.client("ecs").update_service(
            cluster=resolved,
            service=service_name(env),
            forceNewDeployment=True,
        )


def scale(
    env: str,
    session: boto3.Session,
    count: int,
    *,
    yes: bool = False,
    cluster: str | None = None,
) -> None:
    resolved = assert_cluster(env, cluster)
    if count < 0:
        raise SystemExit("scale count must be zero or greater")
    if count == 0 and not yes:
        raise SystemExit("refusing to scale to 0 without --yes")
    session.client("ecs").update_service(
        cluster=resolved,
        service=service_name(env),
        desiredCount=count,
    )
    logger.info("set %s desired count to %s", service_name(env), count)


def park(env: str, session: boto3.Session, *, cluster: str | None = None) -> None:
    if env != "staging":
        raise SystemExit("park is staging only")
    resolved = assert_cluster(env, cluster)
    # Pin the scaler before desired count, or a lean policy starts a task again.
    _register_capacity(session, resolved, env, minimum=0, maximum=0)
    session.client("ecs").update_service(
        cluster=resolved,
        service=service_name(env),
        desiredCount=0,
    )
    session.client("rds").stop_db_instance(DBInstanceIdentifier=db_instance(env))
    logger.info("parked staging")


def unpark(
    env: str,
    session: boto3.Session,
    *,
    cluster: str | None = None,
    sleep: Sleep = time.sleep,
    timeout: float = 900,
) -> None:
    if env != "staging":
        raise SystemExit("unpark is staging only")
    resolved = assert_cluster(env, cluster)
    rds = session.client("rds")
    identifier = db_instance(env)
    rds.start_db_instance(DBInstanceIdentifier=identifier)
    _wait_db_available(rds, identifier, sleep=sleep, timeout=timeout)
    # Lean launch capacity. A full-profile stack has no target of its own;
    # the next full apply does not delete this one. See the runbook.
    _register_capacity(session, resolved, env, minimum=1, maximum=2)
    session.client("ecs").update_service(
        cluster=resolved,
        service=service_name(env),
        desiredCount=1,
    )
    logger.info("unparked staging")


def cost(
    env: str,
    session: boto3.Session,
    *,
    cluster: str | None = None,
    today: datetime | None = None,
) -> str:
    assert_cluster(env, cluster)
    moment = today or datetime.now(timezone.utc)
    start = moment.date().replace(day=1)
    end = moment.date() + timedelta(days=1)
    response = session.client("ce").get_cost_and_usage(
        TimePeriod={"Start": start.isoformat(), "End": end.isoformat()},
        Granularity="MONTHLY",
        Metrics=["UnblendedCost"],
        Filter={"Tags": {"Key": "Environment", "Values": [env]}},
        GroupBy=[{"Type": "DIMENSION", "Key": "SERVICE"}],
    )
    return _format_cost(response)


def _normalize_secret(name: str, value: str) -> str:
    """Return the string to store. ``app`` must be the four-key JSON object.

    JSON errors do not include the document. ``secret_id`` still rejects unknown
    names, and it runs after this so a bad document never reaches AWS.
    """

    if name != APP_SECRET:
        return value
    try:
        parsed = json.loads(value)
    except json.JSONDecodeError:
        raise ValueError("app secret must be a JSON object") from None
    if not isinstance(parsed, dict):
        raise ValueError("app secret must be a JSON object")
    missing = [
        key for key in JSON_KEYS if not isinstance(parsed.get(key), str) or parsed[key] == ""
    ]
    if missing:
        listed = ", ".join(missing)
        raise ValueError(f"app secret must contain non-empty strings for: {listed}")
    unexpected = sorted(key for key in parsed if key not in JSON_KEYS)
    if unexpected:
        listed = ", ".join(unexpected)
        raise ValueError(f"app secret has unexpected keys: {listed}")
    return json.dumps({key: parsed[key] for key in JSON_KEYS}, separators=(",", ":"))


def _register_capacity(
    session: boto3.Session,
    cluster: str,
    env: str,
    *,
    minimum: int,
    maximum: int,
) -> None:
    session.client("application-autoscaling").register_scalable_target(
        ServiceNamespace="ecs",
        ResourceId=f"service/{cluster}/{service_name(env)}",
        ScalableDimension="ecs:service:DesiredCount",
        MinCapacity=minimum,
        MaxCapacity=maximum,
    )


def _format_cost(response: dict[str, object]) -> str:
    lines: list[str] = []
    total = 0.0
    results = response.get("ResultsByTime") or []
    if results:
        groups = results[0].get("Groups") or []  # type: ignore[union-attr]
        for group in groups:
            keys = group.get("Keys") or ["unknown"]
            amount = float(group["Metrics"]["UnblendedCost"]["Amount"])
            total += amount
            lines.append(f"{keys[0]} {amount:.2f}")
        if not groups:
            raw = results[0].get("Total", {}).get("UnblendedCost", {}).get("Amount", "0")
            total = float(raw)
    lines.append(f"total {total:.2f}")
    return "\n".join(lines)


def _register_image(ecs: object, family: str, image: str, container_name: str) -> None:
    described = ecs.describe_task_definition(taskDefinition=family)["taskDefinition"]  # type: ignore[attr-defined]
    containers = []
    found = False
    for container in described["containerDefinitions"]:
        updated = dict(container)
        if updated.get("name") == container_name:
            updated["image"] = image
            found = True
        containers.append(updated)
    if not found:
        raise SystemExit(f"task definition {family} has no {container_name} container")
    payload: dict[str, object] = {
        "family": described["family"],
        "containerDefinitions": containers,
    }
    for key in (
        "taskRoleArn",
        "executionRoleArn",
        "networkMode",
        "volumes",
        "placementConstraints",
        "requiresCompatibilities",
        "cpu",
        "memory",
        "runtimePlatform",
        "ephemeralStorage",
    ):
        value = described.get(key)
        if value not in (None, [], {}):
            payload[key] = value
    ecs.register_task_definition(**payload)  # type: ignore[attr-defined]


def _service_network(ecs: object, cluster: str, service: str) -> dict[str, object]:
    svc = _one_service(ecs, cluster, service)
    network = svc.get("networkConfiguration")
    if not network:
        raise SystemExit(f"service {service} has no network configuration")
    return network


def _one_service(ecs: object, cluster: str, service: str) -> dict[str, object]:
    response = ecs.describe_services(cluster=cluster, services=[service])  # type: ignore[attr-defined]
    services = response.get("services") or []
    if not services or services[0].get("status") == "MISSING":
        raise SystemExit(f"service {service} was not found in {cluster}")
    return services[0]


def _wait_exit(ecs: object, cluster: str, task_arn: str, *, sleep: Sleep, timeout: float) -> int:
    deadline = time.monotonic() + timeout
    while True:
        response = ecs.describe_tasks(cluster=cluster, tasks=[task_arn])  # type: ignore[attr-defined]
        tasks = response.get("tasks") or []
        if tasks and tasks[0].get("lastStatus") == "STOPPED":
            codes = [item.get("exitCode") for item in tasks[0].get("containers", []) if "exitCode" in item]
            if not codes:
                return 1
            return int(codes[0])
        if time.monotonic() >= deadline:
            raise SystemExit(f"migrate task {task_arn} did not stop")
        sleep(5)


def _wait_steady(
    session: boto3.Session,
    env: str,
    cluster: str,
    *,
    sleep: Sleep,
    timeout: float,
) -> None:
    ecs = session.client("ecs")
    elbv2 = session.client("elbv2")
    group_arn = _target_group_arn(elbv2, env)
    deadline = time.monotonic() + timeout
    while True:
        svc = _one_service(ecs, cluster, service_name(env))
        deployments = svc.get("deployments") or []
        primary = next((item for item in deployments if item.get("status") == "PRIMARY"), None)
        steady = False
        if primary is not None and len(deployments) == 1:
            rollout = primary.get("rolloutState", "COMPLETED")
            steady = primary.get("runningCount") == primary.get("desiredCount") and rollout == "COMPLETED"
        health = elbv2.describe_target_health(TargetGroupArn=group_arn)
        descriptions = health.get("TargetHealthDescriptions", [])
        states = [item.get("TargetHealth", {}).get("State") for item in descriptions]
        desired = int(svc.get("desiredCount") or 0)
        targets_ok = desired == 0 or (bool(states) and all(state == "healthy" for state in states))
        if steady and targets_ok:
            return
        if time.monotonic() >= deadline:
            raise SystemExit("service did not become healthy")
        sleep(5)


def _wait_db_available(rds: object, identifier: str, *, sleep: Sleep, timeout: float) -> None:
    deadline = time.monotonic() + timeout
    while True:
        response = rds.describe_db_instances(DBInstanceIdentifier=identifier)  # type: ignore[attr-defined]
        status = response["DBInstances"][0].get("DBInstanceStatus")
        if status == "available":
            return
        if time.monotonic() >= deadline:
            raise SystemExit(f"{identifier} did not become available (last status {status})")
        sleep(5)


def _target_group_arn(elbv2: object, env: str) -> str:
    name = target_group(env)
    response = elbv2.describe_target_groups(Names=[name])  # type: ignore[attr-defined]
    groups = response.get("TargetGroups") or []
    if not groups:
        raise SystemExit(f"target group {name} was not found")
    return str(groups[0]["TargetGroupArn"])


def _split_task_definition(arn: str) -> tuple[str, int]:
    tail = arn.rsplit("/", 1)[-1]
    family, revision = tail.rsplit(":", 1)
    return family, int(revision)


def _parse_since(value: str, *, now: datetime | None = None) -> datetime:
    moment = now or datetime.now(timezone.utc)
    if value.endswith("m") and value[:-1].isdigit():
        return moment - timedelta(minutes=int(value[:-1]))
    if value.endswith("h") and value[:-1].isdigit():
        return moment - timedelta(hours=int(value[:-1]))
    if value.endswith("d") and value[:-1].isdigit():
        return moment - timedelta(days=int(value[:-1]))
    parsed = datetime.fromisoformat(value)
    if parsed.tzinfo is None:
        parsed = parsed.replace(tzinfo=timezone.utc)
    return parsed
