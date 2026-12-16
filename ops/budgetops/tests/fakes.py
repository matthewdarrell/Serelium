"""Test doubles that still call moto, then shape waiter responses."""

from __future__ import annotations

import copy
from typing import Any


class BoomSession:
    """A session whose client() must not be called."""

    region_name = "us-east-1"

    def client(self, *args: object, **kwargs: object) -> None:
        raise AssertionError("AWS client was created")


class ScriptedSession:
    """boto3 session proxy. Records calls and makes wait loops finish."""

    def __init__(self, session: Any, migrate_exit: int = 0, force_available: bool = False) -> None:
        self._session = session
        self.migrate_exit = migrate_exit
        self.force_available = force_available
        self.calls: list[tuple[str, str, dict[str, Any]]] = []
        self.region_name = session.region_name

    def client(self, name: str, **kwargs: Any) -> "ClientProxy":
        return ClientProxy(self._session.client(name, **kwargs), name, self)


class ClientProxy:
    def __init__(self, real: Any, service: str, script: ScriptedSession) -> None:
        self._real = real
        self._service = service
        self._script = script

    def __getattr__(self, name: str) -> Any:
        attr = getattr(self._real, name)
        if not callable(attr):
            return attr

        def call(*args: object, **kwargs: Any) -> Any:
            self._script.calls.append((self._service, name, kwargs))
            result = copy.deepcopy(attr(*args, **kwargs))
            return self._rewrite(name, result)

        return call

    def _rewrite(self, method: str, result: dict[str, Any]) -> dict[str, Any]:
        if self._service == "ecs" and method == "describe_tasks":
            for task in result.get("tasks") or []:
                task["lastStatus"] = "STOPPED"
                containers = task.get("containers") or [{"name": "migrate"}]
                containers[0]["exitCode"] = self._script.migrate_exit
                task["containers"] = containers
        if self._service == "ecs" and method == "describe_services":
            for service in result.get("services") or []:
                desired = service.get("desiredCount", 0)
                service["runningCount"] = desired
                service["deployments"] = [
                    {
                        "status": "PRIMARY",
                        "desiredCount": desired,
                        "runningCount": desired,
                        "rolloutState": "COMPLETED",
                    }
                ]
        if self._service == "elbv2" and method == "describe_target_health":
            result["TargetHealthDescriptions"] = [
                {
                    "Target": {"Id": "10.20.1.10", "Port": 8080},
                    "TargetHealth": {"State": "healthy"},
                }
            ]
        if self._service == "rds" and method == "describe_db_instances" and self._script.force_available:
            for instance in result.get("DBInstances") or []:
                instance["DBInstanceStatus"] = "available"
        return result
