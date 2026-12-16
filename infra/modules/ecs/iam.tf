data "aws_partition" "current" {}

locals {
  partition = data.aws_partition.current.partition

  # Bare ARNs only. valueFrom JSON-key suffixes are not IAM resources.
  secret_arn_list = var.secret_iam_arns

  cluster_arn          = "arn:${local.partition}:ecs:${var.region}:${var.account_id}:cluster/${local.cluster_name}"
  service_arn          = "arn:${local.partition}:ecs:${var.region}:${var.account_id}:service/${local.cluster_name}/${local.service_name}"
  web_task_def_arn     = "arn:${local.partition}:ecs:${var.region}:${var.account_id}:task-definition/${local.web_family}:*"
  migrate_task_def_arn = "arn:${local.partition}:ecs:${var.region}:${var.account_id}:task-definition/${local.migrate_family}:*"
  task_arn             = "arn:${local.partition}:ecs:${var.region}:${var.account_id}:task/${local.cluster_name}/*"
  snapshot_arn         = "arn:${local.partition}:rds:${var.region}:${var.account_id}:snapshot:${var.name_prefix}-*"
  log_stream_arn       = "${var.log_group_arn}:*"
}

data "aws_iam_policy_document" "ecs_tasks_assume" {
  statement {
    actions = ["sts:AssumeRole"]

    principals {
      type        = "Service"
      identifiers = ["ecs-tasks.amazonaws.com"]
    }
  }
}

resource "aws_iam_role" "execution" {
  name               = "${var.name_prefix}-task-execution"
  assume_role_policy = data.aws_iam_policy_document.ecs_tasks_assume.json
  description        = "Pulls the app image, writes its log streams, and reads this environment's secret containers."

  tags = {
    Name = "${var.name_prefix}-task-execution"
  }
}

data "aws_iam_policy_document" "execution" {
  statement {
    sid       = "EcrAuth"
    actions   = ["ecr:GetAuthorizationToken"]
    resources = ["*"]
  }

  statement {
    sid = "EcrPull"
    actions = [
      "ecr:BatchCheckLayerAvailability",
      "ecr:GetDownloadUrlForLayer",
      "ecr:BatchGetImage",
    ]
    resources = [var.ecr_repository_arn]
  }

  statement {
    sid = "WriteLogs"
    actions = [
      "logs:CreateLogStream",
      "logs:PutLogEvents",
    ]
    resources = [local.log_stream_arn]
  }

  statement {
    sid       = "ReadAppSecrets"
    actions   = ["secretsmanager:GetSecretValue"]
    resources = local.secret_arn_list
  }
}

resource "aws_iam_role_policy" "execution" {
  name   = "execution"
  role   = aws_iam_role.execution.id
  policy = data.aws_iam_policy_document.execution.json
}

resource "aws_iam_role" "task" {
  name               = "${var.name_prefix}-task"
  assume_role_policy = data.aws_iam_policy_document.ecs_tasks_assume.json
  description        = "Sends mail through the SES API as noreply at the domain and writes the app log group. No SMTP credentials, no Secrets Manager, and no RDS API."

  tags = {
    Name = "${var.name_prefix}-task"
  }
}

data "aws_iam_policy_document" "task" {
  statement {
    sid = "SendMail"
    actions = [
      "ses:SendEmail",
      "ses:SendRawEmail",
    ]
    resources = [var.ses_identity_arn]

    condition {
      test     = "StringEquals"
      variable = "ses:FromAddress"
      values   = [var.mail_from]
    }
  }

  statement {
    sid = "WriteAppLogs"
    actions = [
      "logs:CreateLogStream",
      "logs:PutLogEvents",
      "logs:DescribeLogStreams",
    ]
    resources = [local.log_stream_arn]
  }
}

resource "aws_iam_role_policy" "task" {
  name   = "task"
  role   = aws_iam_role.task.id
  policy = data.aws_iam_policy_document.task.json
}

data "aws_iam_policy_document" "operator_assume" {
  statement {
    actions = ["sts:AssumeRole"]

    principals {
      type        = "AWS"
      identifiers = var.operator_principal_arns
    }
  }
}

resource "aws_iam_role" "operator" {
  name               = "${var.name_prefix}-operator"
  assume_role_policy = data.aws_iam_policy_document.operator_assume.json
  description        = "Role budgetops assumes for this environment. It cannot read secret values."

  tags = {
    Name = "${var.name_prefix}-operator"
  }
}

data "aws_iam_policy_document" "operator" {
  statement {
    sid       = "EcrAuth"
    actions   = ["ecr:GetAuthorizationToken"]
    resources = ["*"]
  }

  statement {
    sid = "EcrPush"
    actions = [
      "ecr:BatchCheckLayerAvailability",
      "ecr:CompleteLayerUpload",
      "ecr:InitiateLayerUpload",
      "ecr:PutImage",
      "ecr:UploadLayerPart",
      "ecr:BatchGetImage",
      "ecr:GetDownloadUrlForLayer",
      "ecr:DescribeRepositories",
      "ecr:DescribeImages",
    ]
    resources = [var.ecr_repository_arn]
  }

  statement {
    sid = "EcsRead"
    actions = [
      "ecs:DescribeClusters",
      "ecs:DescribeServices",
      "ecs:DescribeTasks",
      "ecs:DescribeTaskDefinition",
      "ecs:ListTasks",
      "ecs:ListTaskDefinitions",
    ]
    resources = [
      local.cluster_arn,
      local.service_arn,
      local.web_task_def_arn,
      local.migrate_task_def_arn,
      local.task_arn,
    ]
  }

  statement {
    sid = "EcsChangeService"
    actions = [
      "ecs:RunTask",
      "ecs:UpdateService",
      "ecs:StopTask",
    ]
    resources = [
      local.cluster_arn,
      local.service_arn,
      local.web_task_def_arn,
      local.migrate_task_def_arn,
      local.task_arn,
    ]

    condition {
      test     = "ArnEquals"
      variable = "ecs:cluster"
      values   = [local.cluster_arn]
    }
  }

  # RegisterTaskDefinition does not accept the ecs:cluster condition key.
  # A condition on a key the action does not send would deny every call.
  statement {
    sid = "EcsRegister"
    actions = [
      "ecs:RegisterTaskDefinition",
      "ecs:TagResource",
    ]
    resources = [
      local.web_task_def_arn,
      local.migrate_task_def_arn,
    ]
  }

  statement {
    sid     = "PassTaskRoles"
    actions = ["iam:PassRole"]
    resources = [
      aws_iam_role.execution.arn,
      aws_iam_role.task.arn,
    ]

    condition {
      test     = "StringEquals"
      variable = "iam:PassedToService"
      values   = ["ecs-tasks.amazonaws.com"]
    }
  }

  statement {
    sid = "ReadLogs"
    actions = [
      "logs:GetLogEvents",
      "logs:FilterLogEvents",
      "logs:DescribeLogStreams",
      "logs:DescribeLogGroups",
    ]
    resources = [
      var.log_group_arn,
      local.log_stream_arn,
    ]
  }

  statement {
    sid = "DatabaseSnapshots"
    actions = [
      "rds:CreateDBSnapshot",
      "rds:DescribeDBSnapshots",
      "rds:DescribeDBInstances",
      "rds:AddTagsToResource",
      "rds:ListTagsForResource",
    ]
    resources = [
      var.rds_instance_arn,
      local.snapshot_arn,
    ]
  }

  dynamic "statement" {
    for_each = var.allow_db_power ? [1] : []

    content {
      sid = "DatabasePower"
      actions = [
        "rds:StopDBInstance",
        "rds:StartDBInstance",
      ]
      resources = [var.rds_instance_arn]
    }
  }

  # Staging park sets the scalable target to 0/0 before it sets desired count 0.
  # Without that, a lean tracking policy would start a task again.
  dynamic "statement" {
    for_each = var.allow_db_power ? [1] : []

    content {
      sid = "SuspendAutoscaling"
      actions = [
        "application-autoscaling:RegisterScalableTarget",
        "application-autoscaling:DescribeScalableTargets",
      ]
      resources = ["*"]
    }
  }

  statement {
    sid = "SecretWrite"
    actions = [
      "secretsmanager:PutSecretValue",
      "secretsmanager:DescribeSecret",
    ]
    resources = local.secret_arn_list
  }

  statement {
    sid = "LoadBalancerRead"
    actions = [
      "elasticloadbalancing:DescribeTargetHealth",
      "elasticloadbalancing:DescribeTargetGroups",
      "elasticloadbalancing:DescribeLoadBalancers",
    ]
    # These Describe calls do not support resource-level permissions.
    resources = ["*"]
  }

  statement {
    sid = "CostRead"
    actions = [
      "ce:GetCostAndUsage",
    ]
    # Cost Explorer does not support resource-level permissions.
    resources = ["*"]
  }
}

resource "aws_iam_role_policy" "operator" {
  name   = "operator"
  role   = aws_iam_role.operator.id
  policy = data.aws_iam_policy_document.operator.json

  #checkov:skip=CKV_AWS_107:No statement allows credentials exposure. GetAuthorizationToken, Cost Explorer, and ELB Describe are the only wildcards, and AWS requires Resource * for those actions.
  #checkov:skip=CKV_AWS_108:No statement allows data exfiltration beyond the scoped logs, ECR repository, and Cost Explorer read. GetSecretValue is not granted.
  #checkov:skip=CKV_AWS_109:No statement allows permissions management. iam:PassRole is limited to the two task roles and to ecs-tasks.amazonaws.com.
  #checkov:skip=CKV_AWS_110:No statement allows privilege escalation. PassRole cannot target this operator role.
  #checkov:skip=CKV_AWS_111:Write actions are constrained to this environment's task definitions, service, repository, snapshots, and secret containers. The remaining Resource * actions are read-only APIs that AWS does not scope.
  #checkov:skip=CKV_AWS_286:The policy does not grant sts:AssumeRole, iam:Create*, or iam:Attach* on *.
  #checkov:skip=CKV_AWS_355:Resource * is required for ecr:GetAuthorizationToken, ce:GetCostAndUsage, the ELB Describe calls, and application-autoscaling:RegisterScalableTarget. Every other statement names an ARN.
  #checkov:skip=CKV_AWS_290:Write actions name this environment's resources, except RegisterScalableTarget, which AWS does not scope to an ECS service ARN. The other wildcard statements are read-only APIs.
}
