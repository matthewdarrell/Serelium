"""Resource names shared with Terraform.

The prefix is ``budget-staging`` or ``budget-prod``. Commands derive every
AWS name from ``--env`` and refuse to continue when a cluster override does
not match that environment.
"""

from __future__ import annotations

ENVIRONMENTS = ("staging", "prod")

ECR_REPOSITORY = "budget-app"

# Lean stores these four keys in one JSON secret named app.
# Full keeps a separate container per key. Both names are accepted.
APP_SECRET = "app"

JSON_KEYS = (
    "database",
    "stripe-secret",
    "stripe-webhook",
    "admin-bootstrap",
    "data-encryption",
)

SECRET_NAMES = (APP_SECRET,) + JSON_KEYS


class ClusterMismatch(Exception):
    """The cluster name does not belong to ``--env``."""

    def __init__(self, env: str, cluster: str) -> None:
        self.env = env
        self.cluster = cluster
        expected = cluster_name(env)
        super().__init__(
            f"cluster {cluster} does not match --env {env} (expected {expected})"
        )


def cluster_name(env: str) -> str:
    _check_env(env)
    return f"budget-{env}-cluster"


def service_name(env: str) -> str:
    _check_env(env)
    return f"budget-{env}-web"


def web_family(env: str) -> str:
    _check_env(env)
    return f"budget-{env}-web"


def migrate_family(env: str) -> str:
    _check_env(env)
    return f"budget-{env}-migrate"


def log_group(env: str) -> str:
    _check_env(env)
    return f"/budget/{env}/app"


def db_instance(env: str) -> str:
    _check_env(env)
    return f"budget-{env}-postgres"


def target_group(env: str) -> str:
    _check_env(env)
    return f"budget-{env}-web"


def secret_id(env: str, name: str) -> str:
    _check_env(env)
    if name not in SECRET_NAMES:
        allowed = ", ".join(SECRET_NAMES)
        raise ValueError(f"unknown secret {name!r}; expected one of {allowed}")
    return f"budget-{env}/{name}"


def assert_cluster(env: str, cluster: str | None) -> str:
    """Return the cluster name, or raise before any AWS call."""

    expected = cluster_name(env)
    resolved = expected if cluster is None else cluster
    if resolved != expected:
        raise ClusterMismatch(env, resolved)
    return resolved


def _check_env(env: str) -> None:
    if env not in ENVIRONMENTS:
        raise ValueError(f"env must be staging or prod, got {env!r}")
