"""Each budgetops command's AWS calls, with docker and git mocked."""

from __future__ import annotations

import json
import logging
import subprocess
from datetime import datetime, timezone
from pathlib import Path

import boto3
import pytest
from click.testing import CliRunner

from budgetops.cli import cli
from budgetops.names import ClusterMismatch
from budgetops.operations import (
    DeployResult,
    cost,
    db_snapshot,
    deploy,
    format_status,
    iter_log_events,
    list_snapshots,
    park,
    rollback,
    scale,
    set_secret,
    status,
    unpark,
)
from tests.fakes import BoomSession, ScriptedSession

REGION = "us-east-1"
SECRET = "value-from-stdin-fake"
FILE_SECRET = "value-from-file-fake"


def _no_sleep(_seconds: float) -> None:
    return None


def _runner(calls: list[tuple[list[str], str | None]]):
    def run(args, input_text=None):
        calls.append((list(args), input_text))
        return subprocess.CompletedProcess(list(args), 0, stdout="", stderr="")

    return run


def _ecs_methods(session: ScriptedSession) -> list[str]:
    return [name for service, name, _kwargs in session.calls if service == "ecs"]


def _desired(env: str) -> int:
    service = boto3.client("ecs", region_name=REGION).describe_services(
        cluster=f"budget-{env}-cluster",
        services=[f"budget-{env}-web"],
    )["services"][0]
    return int(service["desiredCount"])


def _rds_status(env: str) -> str:
    instance = boto3.client("rds", region_name=REGION).describe_db_instances(
        DBInstanceIdentifier=f"budget-{env}-postgres"
    )["DBInstances"][0]
    return str(instance["DBInstanceStatus"])


def test_status_reads_service_targets_and_rds(aws) -> None:
    info = status("staging", aws)
    text = format_status(info)
    assert info["cluster"] == "budget-staging-cluster"
    assert info["service"] == "budget-staging-web"
    assert info["desired"] == 1
    assert info["rds_identifier"] == "budget-staging-postgres"
    assert info["rds_status"] == "available"
    assert "healthy_targets:" in text
    assert "budget-staging-postgres available" in text


def test_deploy_order_and_hidden_registry_password(aws, caplog: pytest.LogCaptureFixture) -> None:
    caplog.set_level(logging.DEBUG, logger="budgetops")
    session = ScriptedSession(aws, migrate_exit=0)
    calls: list[tuple[list[str], str | None]] = []
    result = deploy(
        "staging",
        session,
        runner=_runner(calls),
        sha=lambda: "abc123",
        context="/ctx",
        sleep=_no_sleep,
        timeout=5,
    )

    assert result.updated is True
    assert result.migrate_exit_code == 0
    assert result.steps == ["push", "run_migrate_task", "wait_migrate", "update_service", "wait_stable"]

    assert calls[0][0] == ["docker", "build", "-f", "Dockerfile.saas", "-t", "budget-app:abc123", "/ctx"]
    login = next(item for item in calls if item[0][1] == "login")
    assert login[0][:3] == ["docker", "login", "--username"]
    assert "--password-stdin" in login[0]
    assert "--password" not in login[0]
    assert login[1]
    assert login[1] not in " ".join(login[0])
    push = next(item for item in calls if item[0][1] == "push")
    assert push[0][2].endswith("/budget-app:abc123")
    assert login[1] not in caplog.text
    assert login[1] not in " ".join(result.steps)

    methods = _ecs_methods(session)
    assert methods.index("run_task") < methods.index("update_service")
    registrations = [index for index, name in enumerate(methods) if name == "register_task_definition"]
    assert registrations[0] < methods.index("run_task") < registrations[1] < methods.index("update_service")
    run_kwargs = next(kwargs for service, name, kwargs in session.calls if name == "run_task")
    assert run_kwargs["cluster"] == "budget-staging-cluster"
    assert run_kwargs["taskDefinition"] == "budget-staging-migrate"
    assert run_kwargs["launchType"] == "FARGATE"


def test_deploy_migrate_failure_does_not_update_service(aws) -> None:
    session = ScriptedSession(aws, migrate_exit=1)
    calls: list[tuple[list[str], str | None]] = []
    result = deploy(
        "staging",
        session,
        runner=_runner(calls),
        sha=lambda: "abc123",
        context=".",
        sleep=_no_sleep,
        timeout=5,
    )
    assert result.updated is False
    assert result.migrate_exit_code == 1
    assert result.steps == ["push", "run_migrate_task", "wait_migrate"]
    assert "update_service" not in _ecs_methods(session)


def test_deploy_cluster_mismatch_makes_no_calls() -> None:
    calls: list[tuple[list[str], str | None]] = []

    def runner(args, input_text=None):
        calls.append((list(args), input_text))
        raise AssertionError("docker was called")

    with pytest.raises(ClusterMismatch):
        deploy(
            "staging",
            BoomSession(),
            cluster="budget-prod-cluster",
            runner=runner,
            sha=lambda: "abc123",
        )
    assert calls == []


def test_cli_cluster_mismatch_does_not_open_a_session(monkeypatch: pytest.MonkeyPatch) -> None:
    def no_session(*_args, **_kwargs):
        raise AssertionError("session_for was called")

    monkeypatch.setattr("budgetops.cli.session_for", no_session)
    result = CliRunner().invoke(cli, ["--env", "staging", "--cluster", "budget-prod-cluster", "status"])
    assert result.exit_code != 0
    assert "does not match" in result.output


def test_cli_deploy_reports_migrate_failure(monkeypatch: pytest.MonkeyPatch, aws) -> None:
    def fake_deploy(*_args, **_kwargs):
        return DeployResult(steps=["push", "run_migrate_task", "wait_migrate"], migrate_exit_code=7, updated=False)

    monkeypatch.setattr("budgetops.cli.deploy", fake_deploy)
    result = CliRunner().invoke(cli, ["--env", "staging", "deploy"])
    assert result.exit_code != 0
    assert "migrate exited 7" in result.output
    assert "not updated" in result.output


def test_rollback_uses_previous_revision_and_does_not_run_a_task(aws) -> None:
    session = ScriptedSession(aws)
    previous = rollback("staging", session, sleep=_no_sleep, timeout=5)
    assert previous == "budget-staging-web:1"
    assert "run_task" not in _ecs_methods(session)
    updates = [kwargs for _service, name, kwargs in session.calls if name == "update_service"]
    assert updates[0]["taskDefinition"] == "budget-staging-web:1"
    assert updates[0]["cluster"] == "budget-staging-cluster"


def test_rollback_refuses_the_first_revision(aws) -> None:
    boto3.client("ecs", region_name=REGION).update_service(
        cluster="budget-staging-cluster",
        service="budget-staging-web",
        taskDefinition="budget-staging-web:1",
    )
    with pytest.raises(SystemExit, match="no previous revision"):
        rollback("staging", aws, sleep=_no_sleep, timeout=2)


def test_logs_since_and_follow(aws) -> None:
    batches = list(iter_log_events("staging", aws, since="1h"))
    messages = [event["message"] for batch in batches for event in batch]
    assert messages == ["hello-staging"]

    slept: list[float] = []
    followed = list(
        iter_log_events("prod", aws, since="30m", follow=True, max_polls=2, sleep=slept.append)
    )
    assert [event["message"] for event in followed[0]] == ["hello-prod"]
    assert followed[1] == []
    assert slept == [2]


def test_db_snapshot_and_list(aws) -> None:
    when = datetime(2026, 12, 16, 3, 4, 5, tzinfo=timezone.utc)
    snapshot_id = db_snapshot("prod", aws, now=when)
    assert snapshot_id == "budget-prod-manual-20261216030405"
    identifiers = [item["DBSnapshotIdentifier"] for item in list_snapshots("prod", aws)]
    assert snapshot_id in identifiers
    staging_ids = [item["DBSnapshotIdentifier"] for item in list_snapshots("staging", aws)]
    assert snapshot_id not in staging_ids


def test_secrets_cli_stdin_file_and_redeploy(aws, tmp_path, caplog: pytest.LogCaptureFixture) -> None:
    caplog.set_level(logging.DEBUG)
    runner = CliRunner()
    stdin = runner.invoke(cli, ["--env", "staging", "secrets", "set", "stripe-secret"], input=SECRET + "\n")
    assert stdin.exit_code == 0
    assert stdin.output.strip() == "updated secret stripe-secret"
    assert SECRET not in stdin.output
    assert SECRET not in caplog.text

    path = tmp_path / "secret.txt"
    path.write_text(FILE_SECRET + "\n", encoding="utf-8")
    from_file = runner.invoke(
        cli,
        ["--env", "staging", "secrets", "set", "database", "--file", str(path)],
    )
    assert from_file.exit_code == 0
    assert FILE_SECRET not in from_file.output

    alias = tmp_path / "alias.txt"
    alias.write_text("value-from-alias-fake\n\n", encoding="utf-8")
    aliased = runner.invoke(
        cli,
        ["--env", "prod", "secrets", "set", "admin-bootstrap", "--from-file", str(alias)],
    )
    assert aliased.exit_code == 0
    assert "value-from-alias-fake" not in aliased.output

    session = ScriptedSession(aws)
    set_secret("staging", session, "stripe-webhook", "webhook-fake-not-logged", redeploy=True)
    assert "webhook-fake-not-logged" not in caplog.text
    updates = [kwargs for _service, name, kwargs in session.calls if name == "update_service"]
    assert updates[-1]["forceNewDeployment"] is True

    stored = boto3.client("secretsmanager", region_name=REGION)
    assert stored.get_secret_value(SecretId="budget-staging/stripe-secret")["SecretString"] == SECRET
    assert stored.get_secret_value(SecretId="budget-staging/database")["SecretString"] == FILE_SECRET
    assert stored.get_secret_value(SecretId="budget-prod/admin-bootstrap")["SecretString"] == "value-from-alias-fake\n"
    assert stored.get_secret_value(SecretId="budget-staging/stripe-webhook")["SecretString"] == "webhook-fake-not-logged"


APP_DOCUMENT = {
    "stripe-webhook": "whsec-fake-not-logged",
    "database": "Host=db;Password=fake-db-not-logged",
    "admin-bootstrap": "bootstrap-fake-not-logged",
    "stripe-secret": "sk_test_fake_not_logged",
    "data-encryption": "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=",
}


def _app_json() -> str:
    return json.dumps(APP_DOCUMENT)


def test_app_secret_replaces_the_whole_document(aws, tmp_path, caplog: pytest.LogCaptureFixture) -> None:
    caplog.set_level(logging.DEBUG)
    runner = CliRunner()
    raw = _app_json() + "\n"
    stdin = runner.invoke(cli, ["--env", "staging", "secrets", "set", "app"], input=raw)
    assert stdin.exit_code == 0
    assert stdin.output.strip() == "updated secret app"
    for secret_value in APP_DOCUMENT.values():
        assert secret_value not in stdin.output
        assert secret_value not in caplog.text

    path = tmp_path / "app.json"
    path.write_text(raw, encoding="utf-8")
    from_file = runner.invoke(
        cli,
        ["--env", "prod", "secrets", "set", "app", "--file", str(path)],
    )
    assert from_file.exit_code == 0
    assert "fake-db-not-logged" not in from_file.output

    stored = boto3.client("secretsmanager", region_name=REGION)
    staging_doc = json.loads(stored.get_secret_value(SecretId="budget-staging/app")["SecretString"])
    prod_doc = json.loads(stored.get_secret_value(SecretId="budget-prod/app")["SecretString"])
    expected = {key: APP_DOCUMENT[key] for key in ("database", "stripe-secret", "stripe-webhook", "admin-bootstrap", "data-encryption")}
    assert staging_doc == expected
    assert prod_doc == expected


def test_app_secret_rejects_bad_documents_before_aws() -> None:
    leaked = "sk_test_should_not_leak"
    raw = '{not-json "' + leaked + '"}'
    with pytest.raises(ValueError, match="JSON object") as bad_json:
        set_secret("staging", BoomSession(), "app", raw)
    assert leaked not in str(bad_json.value)
    assert "not-json" not in str(bad_json.value)

    missing = json.dumps({"database": leaked, "stripe-secret": "b", "stripe-webhook": "c"})
    with pytest.raises(ValueError, match="admin-bootstrap") as missing_key:
        set_secret("staging", BoomSession(), "app", missing)
    assert leaked not in str(missing_key.value)

    unexpected = json.dumps({**APP_DOCUMENT, "extra": leaked})
    with pytest.raises(ValueError, match="unexpected keys: extra") as extra_key:
        set_secret("staging", BoomSession(), "app", unexpected)
    assert leaked not in str(extra_key.value)

    cli_result = CliRunner().invoke(cli, ["--env", "staging", "secrets", "set", "app"], input=raw + "\n")
    assert cli_result.exit_code != 0
    assert leaked not in cli_result.output
    assert "JSON object" in cli_result.output


def test_package_does_not_set_local_only_flags() -> None:
    root = Path(__file__).resolve().parents[1] / "budgetops"
    text = "\n".join(path.read_text(encoding="utf-8") for path in root.rglob("*.py"))
    assert "Saas__LocalSmoke" not in text
    assert "Saas__AllowInsecureLocalhost" not in text


def test_secrets_reject_unknown_empty_and_mismatch() -> None:
    with pytest.raises(ValueError, match="unknown secret"):
        set_secret("staging", BoomSession(), "nope", "x")
    with pytest.raises(SystemExit, match="empty"):
        set_secret("staging", BoomSession(), "database", "")
    with pytest.raises(ClusterMismatch):
        set_secret("staging", BoomSession(), "database", "x", cluster="budget-prod-cluster")


def test_cli_unknown_secret(aws) -> None:
    result = CliRunner().invoke(cli, ["--env", "staging", "secrets", "set", "nope"], input="abc\n")
    assert result.exit_code != 0
    assert "unknown secret" in result.output
    assert "abc" not in result.output


def test_scale_refuses_zero_without_yes_and_then_sets_count(aws) -> None:
    with pytest.raises(SystemExit, match="without --yes"):
        scale("staging", BoomSession(), 0, yes=False)
    with pytest.raises(SystemExit, match="zero or greater"):
        scale("staging", BoomSession(), -1)
    assert _desired("staging") == 1

    scale("staging", aws, 0, yes=True)
    assert _desired("staging") == 0
    scale("prod", aws, 4)
    assert _desired("prod") == 4

    result = CliRunner().invoke(cli, ["--env", "staging", "scale", "2"])
    assert result.exit_code == 0
    assert "desired 2" in result.output
    assert _desired("staging") == 2


def test_park_and_unpark_staging_only(aws) -> None:
    with pytest.raises(SystemExit, match="staging only"):
        park("prod", BoomSession())
    with pytest.raises(SystemExit, match="staging only"):
        unpark("prod", BoomSession())
    assert _desired("prod") == 1
    assert _rds_status("prod") == "available"

    session = ScriptedSession(aws)
    park("staging", session)
    pairs = [(service, name) for service, name, _kwargs in session.calls]
    assert pairs.index(("application-autoscaling", "register_scalable_target")) < pairs.index(("ecs", "update_service"))
    assert pairs.index(("ecs", "update_service")) < pairs.index(("rds", "stop_db_instance"))
    parked_target = next(
        kwargs
        for service, name, kwargs in session.calls
        if service == "application-autoscaling" and name == "register_scalable_target"
    )
    assert parked_target["MinCapacity"] == 0
    assert parked_target["MaxCapacity"] == 0
    assert parked_target["ResourceId"] == "service/budget-staging-cluster/budget-staging-web"
    assert _desired("staging") == 0
    assert _rds_status("staging") in {"stopped", "stopping"}

    unpark_session = ScriptedSession(aws, force_available=True)
    unpark("staging", unpark_session, sleep=_no_sleep, timeout=5)
    unpark_pairs = [(service, name) for service, name, _kwargs in unpark_session.calls]
    assert unpark_pairs.index(("rds", "start_db_instance")) < unpark_pairs.index(
        ("application-autoscaling", "register_scalable_target")
    )
    assert unpark_pairs.index(("application-autoscaling", "register_scalable_target")) < unpark_pairs.index(
        ("ecs", "update_service")
    )
    restored = next(
        kwargs
        for service, name, kwargs in unpark_session.calls
        if service == "application-autoscaling" and name == "register_scalable_target"
    )
    assert restored["MinCapacity"] == 1
    assert restored["MaxCapacity"] == 2
    assert _desired("staging") == 1

    prod_park = CliRunner().invoke(cli, ["--env", "prod", "park"])
    prod_unpark = CliRunner().invoke(cli, ["--env", "prod", "unpark"])
    assert prod_park.exit_code != 0
    assert prod_unpark.exit_code != 0
    assert _desired("prod") == 1


def test_cost_month_to_date_by_service(aws) -> None:
    session = ScriptedSession(aws)
    text = cost("staging", session, today=datetime(2026, 12, 16, tzinfo=timezone.utc))
    calls = [kwargs for service, name, kwargs in session.calls if service == "ce" and name == "get_cost_and_usage"]
    assert len(calls) == 1
    assert calls[0]["TimePeriod"] == {"Start": "2026-12-01", "End": "2026-12-17"}
    assert calls[0]["Granularity"] == "MONTHLY"
    assert calls[0]["Metrics"] == ["UnblendedCost"]
    assert calls[0]["Filter"] == {"Tags": {"Key": "Environment", "Values": ["staging"]}}
    assert calls[0]["GroupBy"] == [{"Type": "DIMENSION", "Key": "SERVICE"}]
    assert "total" in text

    echoed = CliRunner().invoke(cli, ["--env", "prod", "cost"])
    assert echoed.exit_code == 0
    assert "total" in echoed.output


def test_cli_status_logs_and_snapshot(aws) -> None:
    status_result = CliRunner().invoke(cli, ["--env", "staging", "--region", "us-east-1", "status"])
    assert status_result.exit_code == 0
    assert "desired: 1" in status_result.output
    assert "budget-staging-cluster" in status_result.output

    logs_result = CliRunner().invoke(cli, ["--env", "staging", "logs", "--since", "2h"])
    assert logs_result.exit_code == 0
    assert "hello-staging" in logs_result.output

    snap = CliRunner().invoke(cli, ["--env", "staging", "db-snapshot"])
    assert snap.exit_code == 0
    snapshot_id = snap.output.strip()
    assert snapshot_id.startswith("budget-staging-manual-")
    listed = CliRunner().invoke(cli, ["--env", "staging", "list-snapshots"])
    assert snapshot_id in listed.output

    parked = CliRunner().invoke(cli, ["--env", "staging", "park"])
    assert parked.exit_code == 0
    assert parked.output.strip() == "parked"
    assert _desired("staging") == 0
