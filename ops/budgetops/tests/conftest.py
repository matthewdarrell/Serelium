"""Seed both environments inside moto. No network calls."""

from __future__ import annotations

import time

import boto3
import pytest
from moto import mock_aws

REGION = "us-east-1"


def _seed(env: str) -> None:
    ec2 = boto3.client("ec2", region_name=REGION)
    octet = "20" if env == "staging" else "30"
    vpc_id = ec2.create_vpc(CidrBlock=f"10.{octet}.0.0/16")["Vpc"]["VpcId"]
    subnet_id = ec2.create_subnet(
        VpcId=vpc_id,
        CidrBlock=f"10.{octet}.1.0/24",
        AvailabilityZone=f"{REGION}a",
    )["Subnet"]["SubnetId"]
    security_group_id = ec2.create_security_group(
        VpcId=vpc_id,
        GroupName=f"budget-{env}-app",
        Description="app tasks",
    )["GroupId"]

    ecs = boto3.client("ecs", region_name=REGION)
    ecs.create_cluster(clusterName=f"budget-{env}-cluster")
    common = {
        "networkMode": "awsvpc",
        "requiresCompatibilities": ["FARGATE"],
        "cpu": "512",
        "memory": "1024",
        "executionRoleArn": f"arn:aws:iam::123456789012:role/budget-{env}-exec",
        "taskRoleArn": f"arn:aws:iam::123456789012:role/budget-{env}-task",
    }
    web = {
        "name": "web",
        "image": "budget-app:seed",
        "essential": True,
        "memory": 1024,
        "portMappings": [{"containerPort": 8080, "protocol": "tcp"}],
    }
    ecs.register_task_definition(family=f"budget-{env}-web", containerDefinitions=[web], **common)
    ecs.register_task_definition(
        family=f"budget-{env}-web",
        containerDefinitions=[{**web, "image": "budget-app:seed-2"}],
        **common,
    )
    ecs.register_task_definition(
        family=f"budget-{env}-migrate",
        containerDefinitions=[{**web, "name": "migrate"}],
        **common,
    )
    ecs.create_service(
        cluster=f"budget-{env}-cluster",
        serviceName=f"budget-{env}-web",
        taskDefinition=f"budget-{env}-web:2",
        desiredCount=1,
        launchType="FARGATE",
        networkConfiguration={
            "awsvpcConfiguration": {
                "subnets": [subnet_id],
                "securityGroups": [security_group_id],
                "assignPublicIp": "DISABLED",
            }
        },
    )

    elbv2 = boto3.client("elbv2", region_name=REGION)
    elbv2.create_target_group(
        Name=f"budget-{env}-web",
        Protocol="HTTP",
        Port=8080,
        VpcId=vpc_id,
        TargetType="ip",
    )

    rds = boto3.client("rds", region_name=REGION)
    rds.create_db_instance(
        DBInstanceIdentifier=f"budget-{env}-postgres",
        DBInstanceClass="db.t3.micro",
        Engine="postgres",
        MasterUsername="budget",
        MasterUserPassword="test-only-not-a-secret",
        AllocatedStorage=20,
    )

    logs = boto3.client("logs", region_name=REGION)
    group = f"/budget/{env}/app"
    logs.create_log_group(logGroupName=group)
    logs.create_log_stream(logGroupName=group, logStreamName="web")
    logs.put_log_events(
        logGroupName=group,
        logStreamName="web",
        logEvents=[{"timestamp": int(time.time() * 1000), "message": f"hello-{env}"}],
    )

    secrets = boto3.client("secretsmanager", region_name=REGION)
    for name in ("app", "database", "stripe-secret", "stripe-webhook", "admin-bootstrap", "data-encryption"):
        secrets.create_secret(Name=f"budget-{env}/{name}", SecretString="seed-placeholder")

    ecr = boto3.client("ecr", region_name=REGION)
    try:
        ecr.create_repository(repositoryName="budget-app")
    except ecr.exceptions.RepositoryAlreadyExistsException:
        pass


@pytest.fixture
def aws():
    with mock_aws():
        _seed("staging")
        _seed("prod")
        yield boto3.Session(region_name=REGION)
