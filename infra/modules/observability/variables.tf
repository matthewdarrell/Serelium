variable "name_prefix" {
  type        = string
  description = "Name prefix, for example budget-staging."
}

variable "environment" {
  type        = string
  description = "staging or prod. Selects the log group path and the budget tag filter."
}

variable "alert_email" {
  type        = string
  description = "Address that receives budget notifications and confirms the alarm SNS subscription."
}

variable "budget_limit_usd" {
  type        = string
  description = "Monthly AWS Budget cap in USD. Staging 150, prod 250, until Matthew changes it."
}

variable "log_retention_days" {
  type        = number
  description = "CloudWatch log retention. 30 in staging, 90 in prod."
}

variable "alb_arn_suffix" {
  type        = string
  description = "Load balancer ARN suffix for alarm dimensions."
}

variable "target_group_arn_suffix" {
  type        = string
  description = "Target group ARN suffix for the unhealthy-host alarm."
}

variable "cluster_name" {
  type        = string
  description = "ECS cluster name for the CPU alarm."
}

variable "service_name" {
  type        = string
  description = "ECS service name for the CPU alarm."
}

variable "db_instance_identifier" {
  type        = string
  description = "RDS instance identifier for the database alarms."
}

variable "account_id" {
  type        = string
  description = "Account id used to constrain who may publish to the alarm topic."
}
