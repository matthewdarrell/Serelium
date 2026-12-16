variable "region" {
  type        = string
  description = "AWS region."
  default     = "us-east-1"
}

variable "domain" {
  type        = string
  description = "Apex domain. This environment creates the hosted zone and the SES identity."
}

variable "alert_email" {
  type        = string
  description = "Inbox for the budget alarm and the SNS subscription. Not a default, so a real address is never committed."
}

variable "image_tag" {
  type        = string
  description = "Initial ECR tag. budgetops deploy registers a git SHA revision after this."
}

variable "operator_principal_arns" {
  type        = list(string)
  description = "IAM user or SSO role ARNs allowed to assume budget-prod-operator."

  validation {
    condition     = length(var.operator_principal_arns) > 0
    error_message = "Pass at least one operator principal ARN."
  }
}

variable "db_instance_class" {
  type        = string
  description = "RDS instance class."
  default     = "db.t4g.small"
}

variable "db_engine_version" {
  type        = string
  description = "RDS PostgreSQL version. Re-check 16.x before apply."
  default     = "16.8"
}

variable "task_cpu" {
  type        = number
  description = "Fargate CPU units."
  default     = 512
}

variable "task_memory" {
  type        = number
  description = "Fargate memory in MiB."
  default     = 1024
}

variable "desired_count" {
  type        = number
  description = "Running task count. There is no park flag in prod."
  default     = 2
}

variable "stripe_price_id" {
  type        = string
  description = "Stripe Price id passed to the app as configuration. Empty until Matthew sets it. Not a secret."
  default     = ""
}

variable "budget_limit_usd" {
  type        = string
  description = "Monthly AWS Budget cap in USD."
  default     = "250"
}
