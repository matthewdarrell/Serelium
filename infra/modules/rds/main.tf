data "aws_caller_identity" "current" {}
data "aws_partition" "current" {}

resource "aws_kms_key" "performance_insights" {
  description             = "Encrypts Performance Insights for ${var.name_prefix}."
  enable_key_rotation     = true
  deletion_window_in_days = 7

  policy = jsonencode({
    Version = "2012-10-17"
    Statement = [
      {
        Sid       = "AllowAccountAdmin"
        Effect    = "Allow"
        Principal = { AWS = "arn:${data.aws_partition.current.partition}:iam::${data.aws_caller_identity.current.account_id}:root" }
        Action    = "kms:*"
        Resource  = "*"
      },
    ]
  })
}

resource "aws_db_subnet_group" "this" {
  name        = "${var.name_prefix}-db"
  description = "Private subnets for ${var.name_prefix} PostgreSQL."
  subnet_ids  = var.subnet_ids

  tags = {
    Name = "${var.name_prefix}-db"
  }
}

resource "aws_db_parameter_group" "this" {
  name        = "${var.name_prefix}-pg16"
  family      = "postgres16"
  description = "Force TLS for ${var.name_prefix}."

  parameter {
    name         = "rds.force_ssl"
    value        = "1"
    apply_method = "pending-reboot"
  }
}

resource "aws_db_instance" "this" {
  identifier = "${var.name_prefix}-postgres"

  engine         = "postgres"
  engine_version = var.engine_version
  instance_class = var.instance_class

  db_name  = "budget"
  username = "budget"
  port     = 5432

  # RDS stores the master password in its own Secrets Manager secret.
  # Terraform state does not contain the password.
  manage_master_user_password = true

  allocated_storage = var.allocated_storage
  storage_type      = "gp3"
  storage_encrypted = true

  db_subnet_group_name   = aws_db_subnet_group.this.name
  vpc_security_group_ids = [var.security_group_id]
  publicly_accessible    = false
  multi_az               = false

  backup_retention_period = var.backup_retention_days
  backup_window           = "03:00-04:00"
  maintenance_window      = "sun:04:30-sun:05:30"
  copy_tags_to_snapshot   = true

  deletion_protection       = var.deletion_protection
  skip_final_snapshot       = var.skip_final_snapshot
  final_snapshot_identifier = var.skip_final_snapshot ? null : "${var.name_prefix}-final"

  auto_minor_version_upgrade            = true
  apply_immediately                     = false
  iam_database_authentication_enabled   = true
  performance_insights_enabled          = true
  performance_insights_kms_key_id       = aws_kms_key.performance_insights.arn
  performance_insights_retention_period = 7
  monitoring_interval                   = 0

  enabled_cloudwatch_logs_exports = ["postgresql", "upgrade"]
  parameter_group_name            = aws_db_parameter_group.this.name

  #checkov:skip=CKV_AWS_157:Single-AZ is the phase-1 cost choice. Multi-AZ roughly doubles the instance line (about $12 staging, about $23 prod) and is listed as an add-on, not the baseline. Failure is downtime until AWS recovers the instance or a snapshot is restored.
  #checkov:skip=CKV_AWS_118:Enhanced monitoring samples OS metrics through an extra CloudWatch charge. CPU, storage, and memory alarms cover the phase-1 paging story.
  #checkov:skip=CKV_AWS_293:Deletion protection is a variable. Prod passes true. Staging passes false so a test environment can be destroyed. Do not copy the staging value into prod.

  tags = {
    Name = "${var.name_prefix}-postgres"
  }
}
