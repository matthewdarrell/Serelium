variable "region" {
  type        = string
  description = "AWS region."
  default     = "us-east-1"
}

variable "domain" {
  type        = string
  description = "Apex domain. Prod creates the hosted zone. Staging only adds its own records."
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
  description = "IAM user or SSO role ARNs allowed to assume budget-staging-operator."

  validation {
    condition     = length(var.operator_principal_arns) > 0
    error_message = "Pass at least one operator principal ARN."
  }
}

variable "db_instance_class" {
  type        = string
  description = "RDS instance class."
  default     = "db.t4g.micro"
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
  description = "Running task count when parked is false."
  default     = 1
}

variable "parked" {
  type        = bool
  description = "When true, the ECS desired count is 0. This does not stop RDS. Day-to-day parking, including the database, is budgetops park."
  default     = false
}

variable "omit_nat" {
  type        = bool
  description = "Staging cost variant. When true, there is no NAT gateway and tasks run in the public subnets with a public IP. The task security group still allows 8080 only from the load balancer. Default false is the baseline in the cost table."
  default     = false
}

variable "stripe_price_id" {
  type        = string
  description = "Stripe Price id passed to the app as configuration. Empty until Matthew sets it. Not a secret."
  default     = ""
}

variable "budget_limit_usd" {
  type        = string
  description = "Monthly AWS Budget cap in USD."
  default     = "150"
}
