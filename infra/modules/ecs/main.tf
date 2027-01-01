locals {
  cluster_name   = "${var.name_prefix}-cluster"
  service_name   = "${var.name_prefix}-web"
  web_family     = "${var.name_prefix}-web"
  migrate_family = "${var.name_prefix}-migrate"

  app_environment = [
    { name = "ASPNETCORE_ENVIRONMENT", value = "Production" },
    { name = "ASPNETCORE_URLS", value = "http://+:8080" },
    { name = "Saas__Enabled", value = "true" },
    { name = "Saas__MigrateOnStartup", value = "false" },
    { name = "Saas__PublicBaseUrl", value = var.public_base_url },
    { name = "Saas__TrialDays", value = "14" },
    { name = "Saas__GraceDays", value = "7" },
    { name = "Saas__Stripe__PriceId", value = var.stripe_price_id },
    # mail_from is noreply@<domain>, the same value as the ses:FromAddress condition.
    # No SMTP host, port, user, or password.
    # Do not set Saas__LocalSmoke or Saas__AllowInsecureLocalhost here.
    { name = "Saas__Email__Provider", value = "Ses" },
    { name = "Saas__Email__From", value = var.mail_from },
    { name = "Saas__Email__SesRegion", value = var.region },
    { name = "DOTNET_EnableDiagnostics", value = "0" },
    { name = "Database__RequireSsl", value = "true" },
  ]

  app_secrets = [
    { name = "ConnectionStrings__DefaultConnection", valueFrom = var.secret_arns["database"] },
    { name = "ADMIN_BOOTSTRAP_PASSWORD", valueFrom = var.secret_arns["admin-bootstrap"] },
    { name = "Saas__Stripe__SecretKey", valueFrom = var.secret_arns["stripe-secret"] },
    { name = "Saas__Stripe__WebhookSecret", valueFrom = var.secret_arns["stripe-webhook"] },
    { name = "DATA_ENCRYPTION_KEY", valueFrom = var.secret_arns["data-encryption"] },
  ]
}

resource "aws_ecs_cluster" "this" {
  name = local.cluster_name

  #checkov:skip=CKV_AWS_65:Container Insights adds a custom-metric charge that is not in the phase-1 cost estimate. Alarms use the basic ECS CPU metric, which does not need Insights.

  setting {
    name  = "containerInsights"
    value = "disabled"
  }

  tags = {
    Name = local.cluster_name
  }
}

resource "aws_ecs_task_definition" "web" {
  family                   = local.web_family
  requires_compatibilities = ["FARGATE"]
  network_mode             = "awsvpc"
  cpu                      = tostring(var.task_cpu)
  memory                   = tostring(var.task_memory)
  execution_role_arn       = aws_iam_role.execution.arn
  task_role_arn            = aws_iam_role.task.arn

  runtime_platform {
    operating_system_family = "LINUX"
    cpu_architecture        = "X86_64"
  }

  volume {
    name = "tmp"
  }

  # The service task does not set MigrateOnly. budgetops deploy runs migrations
  # from the migrate task definition, then rolls this one.
  container_definitions = jsonencode([
    {
      name                   = "web"
      image                  = var.image
      essential              = true
      readonlyRootFilesystem = true
      portMappings = [
        {
          containerPort = 8080
          hostPort      = 8080
          protocol      = "tcp"
        }
      ]
      environment = local.app_environment
      secrets     = local.app_secrets
      mountPoints = [
        {
          sourceVolume  = "tmp"
          containerPath = "/tmp"
          readOnly      = false
        }
      ]
      logConfiguration = {
        logDriver = "awslogs"
        options = {
          awslogs-group         = var.log_group_name
          awslogs-region        = var.region
          awslogs-stream-prefix = "web"
        }
      }
    }
  ])

  tags = {
    Name = local.web_family
  }
}

resource "aws_ecs_task_definition" "migrate" {
  family                   = local.migrate_family
  requires_compatibilities = ["FARGATE"]
  network_mode             = "awsvpc"
  cpu                      = tostring(var.task_cpu)
  memory                   = tostring(var.task_memory)
  execution_role_arn       = aws_iam_role.execution.arn
  task_role_arn            = aws_iam_role.task.arn

  runtime_platform {
    operating_system_family = "LINUX"
    cpu_architecture        = "X86_64"
  }

  volume {
    name = "tmp"
  }

  container_definitions = jsonencode([
    {
      name                   = "migrate"
      image                  = var.image
      essential              = true
      readonlyRootFilesystem = true
      environment = concat(local.app_environment, [
        { name = "MigrateOnly", value = "true" }
      ])
      secrets = local.app_secrets
      mountPoints = [
        {
          sourceVolume  = "tmp"
          containerPath = "/tmp"
          readOnly      = false
        }
      ]
      logConfiguration = {
        logDriver = "awslogs"
        options = {
          awslogs-group         = var.log_group_name
          awslogs-region        = var.region
          awslogs-stream-prefix = "migrate"
        }
      }
    }
  ])

  tags = {
    Name = local.migrate_family
  }
}

resource "aws_ecs_service" "web" {
  #checkov:skip=CKV_AWS_333:Lean sets assign_public_ip so tasks can reach Stripe, SES, and ECR without a NAT gateway. Ingress on 8080 is only from the ALB security group. The app port is not open to the internet. Full sets assign_public_ip false.

  name                               = local.service_name
  cluster                            = aws_ecs_cluster.this.id
  task_definition                    = aws_ecs_task_definition.web.arn
  desired_count                      = var.desired_count
  launch_type                        = "FARGATE"
  platform_version                   = "LATEST"
  enable_execute_command             = false
  health_check_grace_period_seconds  = 60
  deployment_minimum_healthy_percent = 100
  deployment_maximum_percent         = 200

  deployment_circuit_breaker {
    enable   = true
    rollback = true
  }

  network_configuration {
    subnets          = var.app_subnet_ids
    security_groups  = [var.app_security_group_id]
    assign_public_ip = var.assign_public_ip
  }

  load_balancer {
    target_group_arn = var.target_group_arn
    container_name   = "web"
    container_port   = 8080
  }

  # budgetops deploy registers new task definition revisions. Terraform keeps
  # the family shape (env, secrets, cpu) but does not roll the running image
  # back to var.image on the next apply.
  lifecycle {
    ignore_changes = [task_definition]
  }

  tags = {
    Name = local.service_name
  }
}

# Lean only. Full keeps a fixed desired count and does not create these.
# Parked staging passes min 0 and max 0 so the scaler cannot start a task.
# A tracking policy is omitted when max equals min (including 0/0).
resource "aws_appautoscaling_target" "web" {
  count = var.autoscaling_enabled ? 1 : 0

  max_capacity       = var.autoscaling_max
  min_capacity       = var.autoscaling_min
  resource_id        = "service/${aws_ecs_cluster.this.name}/${aws_ecs_service.web.name}"
  scalable_dimension = "ecs:service:DesiredCount"
  service_namespace  = "ecs"
}

resource "aws_appautoscaling_policy" "web_cpu" {
  count = var.autoscaling_enabled && var.autoscaling_max > var.autoscaling_min ? 1 : 0

  name        = "${var.name_prefix}-cpu"
  policy_type = "TargetTrackingScaling"
  # try keeps a count of zero (full, or parked lean) from indexing a missing target.
  resource_id        = try(aws_appautoscaling_target.web[0].resource_id, null)
  scalable_dimension = try(aws_appautoscaling_target.web[0].scalable_dimension, null)
  service_namespace  = try(aws_appautoscaling_target.web[0].service_namespace, null)

  target_tracking_scaling_policy_configuration {
    predefined_metric_specification {
      predefined_metric_type = "ECSServiceAverageCPUUtilization"
    }

    target_value       = var.autoscaling_cpu_target
    scale_in_cooldown  = 300
    scale_out_cooldown = 60
  }
}
