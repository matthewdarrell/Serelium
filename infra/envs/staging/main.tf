provider "aws" {
  region = var.region

  default_tags {
    tags = {
      Project     = "budget"
      Environment = local.environment
      ManagedBy   = "terraform"
    }
  }
}

data "aws_caller_identity" "current" {}

locals {
  environment     = "staging"
  lean            = var.cost_profile == "lean"
  name_prefix     = "budget-${local.environment}"
  hostname        = "staging.${var.domain}"
  public_base_url = "https://${local.hostname}"
  mail_from       = "noreply@${var.domain}"
  cluster_name    = "${local.name_prefix}-cluster"
  service_name    = "${local.name_prefix}-web"
  task_cpu        = local.lean ? 512 : var.task_cpu
  task_memory     = local.lean ? 1024 : var.task_memory
  running_count   = local.lean ? 1 : var.desired_count
  db_class        = local.lean ? "db.t4g.micro" : var.db_instance_class
  log_retention   = local.lean ? 14 : 30
  budget_limit    = coalesce(var.budget_limit_usd, local.lean ? "80" : "150")
}

# Staging is defined here and stays unapplied until enabled is true.
# terraform validate does not evaluate the precondition. terraform plan fails
# closed. terraform destroy does not evaluate it, so a stack applied with
# -var enabled=true can be destroyed without that flag. If a future Terraform
# starts checking it on destroy, pass -var enabled=true on that destroy.
resource "terraform_data" "enabled" {
  lifecycle {
    precondition {
      condition     = var.enabled
      error_message = "Staging is off by default. Pass -var enabled=true to create it on demand. Launch applies prod only."
    }
  }
}

module "network" {
  source = "../../modules/network"

  name_prefix = local.name_prefix
  environment = local.environment
  region      = var.region
  vpc_cidr    = "10.20.0.0/16"
  omit_nat    = local.lean
}

module "ecr" {
  source = "../../modules/ecr"

  manage = false
}

module "secrets" {
  source = "../../modules/secrets"

  name_prefix  = local.name_prefix
  consolidated = local.lean
}

module "ses" {
  source = "../../modules/ses"

  domain = var.domain
  manage = false
}

module "rds" {
  source = "../../modules/rds"

  name_prefix                  = local.name_prefix
  instance_class               = local.db_class
  engine_version               = var.db_engine_version
  multi_az                     = var.multi_az
  subnet_ids                   = module.network.private_subnet_ids
  security_group_id            = module.network.rds_security_group_id
  deletion_protection          = false
  skip_final_snapshot          = true
  enable_performance_insights  = !local.lean
  performance_insights_kms_key = !local.lean
}

module "dns" {
  source = "../../modules/dns"

  domain             = var.domain
  hostname           = local.hostname
  manage_zone        = false
  manage_ses_records = false
  alert_email        = var.alert_email
  region             = var.region
}

module "alb" {
  source = "../../modules/alb"

  name_prefix         = local.name_prefix
  vpc_id              = module.network.vpc_id
  public_subnet_ids   = module.network.public_subnet_ids
  security_group_id   = module.network.alb_security_group_id
  certificate_arn     = module.dns.certificate_arn
  zone_id             = module.dns.zone_id
  hostname            = local.hostname
  deletion_protection = false
}

module "observability" {
  source = "../../modules/observability"

  name_prefix             = local.name_prefix
  environment             = local.environment
  alert_email             = var.alert_email
  budget_limit_usd        = local.budget_limit
  log_retention_days      = local.log_retention
  alb_arn_suffix          = module.alb.arn_suffix
  target_group_arn_suffix = module.alb.target_group_arn_suffix
  cluster_name            = local.cluster_name
  service_name            = local.service_name
  db_instance_identifier  = module.rds.instance_identifier
  account_id              = data.aws_caller_identity.current.account_id
}

module "ecs" {
  source = "../../modules/ecs"

  name_prefix             = local.name_prefix
  region                  = var.region
  account_id              = data.aws_caller_identity.current.account_id
  image                   = "${module.ecr.repository_url}:${var.image_tag}"
  task_cpu                = local.task_cpu
  task_memory             = local.task_memory
  desired_count           = var.parked ? 0 : local.running_count
  app_subnet_ids          = module.network.app_subnet_ids
  app_security_group_id   = module.network.app_security_group_id
  assign_public_ip        = module.network.assign_public_ip
  target_group_arn        = module.alb.target_group_arn
  log_group_name          = module.observability.log_group_name
  log_group_arn           = module.observability.log_group_arn
  secret_arns             = module.secrets.value_from
  secret_iam_arns         = module.secrets.iam_arns
  autoscaling_enabled     = local.lean
  autoscaling_min         = var.parked ? 0 : 1
  autoscaling_max         = var.parked ? 0 : 2
  autoscaling_cpu_target  = 70
  ecr_repository_arn      = module.ecr.repository_arn
  ses_identity_arn        = module.ses.identity_arn
  mail_from               = local.mail_from
  public_base_url         = local.public_base_url
  stripe_price_id         = var.stripe_price_id
  rds_instance_arn        = module.rds.instance_arn
  operator_principal_arns = var.operator_principal_arns
  allow_db_power          = true
}
