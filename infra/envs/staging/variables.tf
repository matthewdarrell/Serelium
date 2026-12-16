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

variable "cost_profile" {
  type        = string
  description = "lean is the launch default: no NAT, one 0.5 vCPU / 1 GB task, db.t4g.micro, one JSON app secret, no Performance Insights key. full keeps one NAT, private tasks, and four secret containers. Staging is not applied unless enabled is true."
  default     = "lean"

  validation {
    condition     = contains(["lean", "full"], var.cost_profile)
    error_message = "cost_profile must be lean or full."
  }
}

variable "enabled" {
  type        = bool
  description = "Staging is off by default. Pass true to create it, then destroy it after the test or park it. Validate does not read this. Plan refuses to create or change the stack while it is false."
  default     = false
}

variable "multi_az" {
  type        = bool
  description = "RDS Multi-AZ. Off in both profiles. About $12 more per month on db.t4g.micro."
  default     = false
}

variable "db_instance_class" {
  type        = string
  description = "RDS instance class when cost_profile is full. Lean always uses db.t4g.micro."
  default     = "db.t4g.micro"
}

variable "db_engine_version" {
  type        = string
  description = "RDS PostgreSQL version. Re-check 16.x before apply."
  default     = "16.8"
}

variable "task_cpu" {
  type        = number
  description = "Fargate CPU units when cost_profile is full. Lean always uses 512."
  default     = 512
}

variable "task_memory" {
  type        = number
  description = "Fargate memory in MiB when cost_profile is full. Lean always uses 1024."
  default     = 1024
}

variable "desired_count" {
  type        = number
  description = "Running task count when cost_profile is full and parked is false. Lean runs 1 unless parked."
  default     = 1
}

variable "parked" {
  type        = bool
  description = "When true, the ECS desired count is 0 and lean autoscaling is pinned to 0 so it cannot start a task. This does not stop RDS. Day-to-day parking, including the database, is budgetops park."
  default     = false
}

variable "stripe_price_id" {
  type        = string
  description = "Stripe Price id passed to the app as configuration. Empty until Matthew sets it. Not a secret."
  default     = ""
}

variable "budget_limit_usd" {
  type        = string
  description = "Monthly AWS Budget cap in USD. Null uses 80 for lean and 150 for full. The budget pages. It does not stop resources."
  default     = null
}
