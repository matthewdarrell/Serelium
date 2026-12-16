"""Command line for budgetops."""

from __future__ import annotations

import logging
import sys
from pathlib import Path

import click

from budgetops.names import ClusterMismatch, assert_cluster
from budgetops.operations import (
    cost,
    db_snapshot,
    deploy,
    format_status,
    iter_log_events,
    list_snapshots,
    park,
    rollback,
    scale,
    session_for,
    set_secret,
    status,
    unpark,
)


def _silence_sdk_logs() -> None:
    # The SDK logs request bodies at DEBUG. Secret values must not land there.
    logging.getLogger("botocore").setLevel(logging.WARNING)
    logging.getLogger("boto3").setLevel(logging.WARNING)
    logging.getLogger("urllib3").setLevel(logging.WARNING)


def _cluster(env: str, cluster: str | None) -> str:
    try:
        return assert_cluster(env, cluster)
    except ClusterMismatch as exc:
        raise click.ClickException(str(exc)) from exc


def read_secret_value(value_file: str | None) -> str:
    """Read a secret from a file or stdin. A single trailing newline is removed.

    The value is not echoed. A tty with no ``--file`` is refused so the secret
    is not typed into a shell that records it.
    """

    if value_file:
        data = Path(value_file).read_text(encoding="utf-8")
    else:
        # CliRunner replaces sys.stdin. click.get_text_stream is deprecated.
        if sys.stdin.isatty():
            raise click.ClickException("pass --file or pipe the value on stdin")
        data = sys.stdin.read()
    if data.endswith("\n"):
        data = data[:-1]
    if data == "":
        raise click.ClickException("secret value is empty")
    return data


@click.group()
@click.option("--env", required=True, type=click.Choice(["staging", "prod"]), help="Environment name prefix.")
@click.option("--profile", default=None, help="AWS shared-config profile. The default chain is used when omitted.")
@click.option("--region", default="us-east-1", show_default=True, help="AWS region.")
@click.option("--cluster", default=None, help="Must be budget-<env>-cluster. Defaults to that name.")
@click.pass_context
def cli(ctx: click.Context, env: str, profile: str | None, region: str, cluster: str | None) -> None:
    """Operate the hosted Budget SaaS. Secret values are never printed."""

    _silence_sdk_logs()
    ctx.ensure_object(dict)
    ctx.obj["env"] = env
    ctx.obj["cluster"] = _cluster(env, cluster)
    ctx.obj["session"] = session_for(profile, region)


@cli.command("status")
@click.pass_context
def status_cmd(ctx: click.Context) -> None:
    """Show desired and running counts, the task revision, target health, and RDS status."""

    info = status(ctx.obj["env"], ctx.obj["session"], cluster=ctx.obj["cluster"])
    click.echo(format_status(info))


@cli.command("deploy")
@click.option("--context", default=".", show_default=True, help="Build context that contains Dockerfile.saas.")
@click.pass_context
def deploy_cmd(ctx: click.Context, context: str) -> None:
    """Build Dockerfile.saas, push the git SHA, migrate, then roll the service."""

    result = deploy(ctx.obj["env"], ctx.obj["session"], cluster=ctx.obj["cluster"], context=context)
    if not result.updated:
        raise click.ClickException(
            f"migrate exited {result.migrate_exit_code}; service was not updated"
        )
    click.echo("deployed")


@cli.command("rollback")
@click.pass_context
def rollback_cmd(ctx: click.Context) -> None:
    """Point the service at the previous task definition revision. Does not migrate."""

    previous = rollback(ctx.obj["env"], ctx.obj["session"], cluster=ctx.obj["cluster"])
    click.echo(f"rolled back to {previous}")


@cli.command("logs")
@click.option("--since", default="1h", show_default=True, help="Window such as 30m, 2h, 1d, or an ISO timestamp.")
@click.option("--follow", is_flag=True, help="Keep reading new events.")
@click.pass_context
def logs_cmd(ctx: click.Context, since: str, follow: bool) -> None:
    """Tail the environment log group."""

    for batch in iter_log_events(
        ctx.obj["env"],
        ctx.obj["session"],
        since=since,
        follow=follow,
        cluster=ctx.obj["cluster"],
    ):
        for event in batch:
            click.echo(event.get("message", ""))


@cli.command("db-snapshot")
@click.pass_context
def db_snapshot_cmd(ctx: click.Context) -> None:
    """Create a manual RDS snapshot."""

    snapshot_id = db_snapshot(ctx.obj["env"], ctx.obj["session"], cluster=ctx.obj["cluster"])
    click.echo(snapshot_id)


@cli.command("list-snapshots")
@click.pass_context
def list_snapshots_cmd(ctx: click.Context) -> None:
    """List snapshots for this environment's instance."""

    for snap in list_snapshots(ctx.obj["env"], ctx.obj["session"], cluster=ctx.obj["cluster"]):
        click.echo(f"{snap.get('DBSnapshotIdentifier')} {snap.get('Status')}")


@cli.group("secrets")
def secrets_group() -> None:
    """Secret container commands. Values are read from stdin or a file and never echoed."""


@secrets_group.command("set")
@click.argument("name")
@click.option(
    "--file",
    "--from-file",
    "value_file",
    type=click.Path(exists=True, dir_okay=False),
    help="Read the value from this file. --from-file is the same option.",
)
@click.option("--redeploy", is_flag=True, help="Force a new deployment so tasks read the new value.")
@click.pass_context
def secrets_set_cmd(ctx: click.Context, name: str, value_file: str | None, redeploy: bool) -> None:
    """Put NAME. The value comes from --file or stdin and is not printed.

    ``app`` replaces the whole JSON document. It does not merge with the current
    value, because the operator role cannot read secrets.
    """

    value = read_secret_value(value_file)
    try:
        set_secret(
            ctx.obj["env"],
            ctx.obj["session"],
            name,
            value,
            redeploy=redeploy,
            cluster=ctx.obj["cluster"],
        )
    except ValueError as exc:
        raise click.ClickException(str(exc)) from None
    click.echo(f"updated secret {name}")


@cli.command("scale")
@click.argument("count", type=int)
@click.option("--yes", is_flag=True, help="Required to scale to 0.")
@click.pass_context
def scale_cmd(ctx: click.Context, count: int, yes: bool) -> None:
    """Set the service desired count."""

    scale(ctx.obj["env"], ctx.obj["session"], count, yes=yes, cluster=ctx.obj["cluster"])
    click.echo(f"desired {count}")


@cli.command("park")
@click.pass_context
def park_cmd(ctx: click.Context) -> None:
    """Staging only. Pin autoscaling at 0, set desired count to 0, and stop RDS."""

    park(ctx.obj["env"], ctx.obj["session"], cluster=ctx.obj["cluster"])
    click.echo("parked")


@cli.command("unpark")
@click.pass_context
def unpark_cmd(ctx: click.Context) -> None:
    """Staging only. Start RDS, then set lean autoscaling (min 1, max 2) and desired count 1."""

    unpark(ctx.obj["env"], ctx.obj["session"], cluster=ctx.obj["cluster"])
    click.echo("unparked")


@cli.command("cost")
@click.pass_context
def cost_cmd(ctx: click.Context) -> None:
    """Print month-to-date unblended cost for the Environment tag, grouped by service."""

    click.echo(cost(ctx.obj["env"], ctx.obj["session"], cluster=ctx.obj["cluster"]))


def main(argv: list[str] | None = None) -> None:
    cli.main(args=argv, prog_name="budgetops", standalone_mode=True)
