variable "name_prefix" {
  type        = string
  description = "Name prefix, for example budget-staging."
}

variable "region" {
  type        = string
  description = "AWS region."
}

variable "account_id" {
  type        = string
  description = "Account id used to build IAM resource ARNs."
}

variable "image" {
  type        = string
  description = "Initial app image, including the registry and tag. budgetops deploy registers later revisions and the service ignores task definition drift."
}

variable "task_cpu" {
  type        = number
  description = "Fargate CPU units. 512 is 0.5 vCPU."
  default     = 512
}

variable "task_memory" {
  type        = number
  description = "Fargate memory in MiB. 1024 is 1 GB."
  default     = 1024
}

variable "desired_count" {
  type        = number
  description = "Service desired count. Staging passes 0 when parked."
}

variable "app_subnet_ids" {
  type        = list(string)
  description = "Subnets for the tasks. Private unless the staging no-NAT variant is on."
}

variable "app_security_group_id" {
  type        = string
  description = "App task security group."
}

variable "assign_public_ip" {
  type        = bool
  description = "True only for the staging no-NAT variant."
  default     = false
}

variable "target_group_arn" {
  type        = string
  description = "ALB target group ARN."
}

variable "log_group_name" {
  type        = string
  description = "CloudWatch log group name."
}

variable "log_group_arn" {
  type        = string
  description = "CloudWatch log group ARN."
}

variable "secret_arns" {
  type        = map(string)
  description = "Secret ARNs keyed by database, stripe-secret, stripe-webhook, and admin-bootstrap."
}

variable "ecr_repository_arn" {
  type        = string
  description = "Shared budget-app repository ARN."
}

variable "ses_identity_arn" {
  type        = string
  description = "SES identity the task role may send as."
}

variable "mail_from" {
  type        = string
  description = "From address constrained on ses:SendEmail and set as Saas__Smtp__From."
}

variable "public_base_url" {
  type        = string
  description = "Public https URL of this environment."
}

variable "stripe_price_id" {
  type        = string
  description = "Stripe Price id. Empty until Matthew sets it. Not a secret."
  default     = ""
}

variable "rds_instance_arn" {
  type        = string
  description = "RDS instance ARN for the operator snapshot and park policy."
}

variable "operator_principal_arns" {
  type        = list(string)
  description = "IAM principals allowed to assume the operator role."
}

variable "allow_db_power" {
  type        = bool
  description = "Allow rds:StopDBInstance and rds:StartDBInstance. Staging only."
  default     = false
}
