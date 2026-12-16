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
  environment     = "prod"
  name_prefix     = "budget-${local.environment}"
  hostname        = var.domain
  public_base_url = "https://${local.hostname}"
  mail_from       = "noreply@${var.domain}"
  cluster_name    = "${local.name_prefix}-cluster"
  service_name    = "${local.name_prefix}-web"
}

module "network" {
  source = "../../modules/network"

  name_prefix = local.name_prefix
  environment = local.environment
  region      = var.region
  vpc_cidr    = "10.30.0.0/16"
  omit_nat    = false
}

module "ecr" {
  source = "../../modules/ecr"

  manage = true
}

module "secrets" {
  source = "../../modules/secrets"

  name_prefix = local.name_prefix
}

module "ses" {
  source = "../../modules/ses"

  domain = var.domain
  manage = true
}

module "rds" {
  source = "../../modules/rds"

  name_prefix         = local.name_prefix
  instance_class      = var.db_instance_class
  engine_version      = var.db_engine_version
  subnet_ids          = module.network.private_subnet_ids
  security_group_id   = module.network.rds_security_group_id
  deletion_protection = true
  skip_final_snapshot = false
}

module "dns" {
  source = "../../modules/dns"

  domain             = var.domain
  hostname           = local.hostname
  manage_zone        = true
  manage_ses_records = true
  dkim_tokens        = module.ses.dkim_tokens
  mail_from_domain   = module.ses.mail_from_domain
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
  deletion_protection = true
}

module "observability" {
  source = "../../modules/observability"

  name_prefix             = local.name_prefix
  environment             = local.environment
  alert_email             = var.alert_email
  budget_limit_usd        = var.budget_limit_usd
  log_retention_days      = 90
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
  task_cpu                = var.task_cpu
  task_memory             = var.task_memory
  desired_count           = var.desired_count
  app_subnet_ids          = module.network.app_subnet_ids
  app_security_group_id   = module.network.app_security_group_id
  assign_public_ip        = false
  target_group_arn        = module.alb.target_group_arn
  log_group_name          = module.observability.log_group_name
  log_group_arn           = module.observability.log_group_arn
  secret_arns             = module.secrets.arns
  ecr_repository_arn      = module.ecr.repository_arn
  ses_identity_arn        = module.ses.identity_arn
  mail_from               = local.mail_from
  public_base_url         = local.public_base_url
  stripe_price_id         = var.stripe_price_id
  rds_instance_arn        = module.rds.instance_arn
  operator_principal_arns = var.operator_principal_arns
  allow_db_power          = false
}
