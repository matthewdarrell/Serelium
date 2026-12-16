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

variable "cost_profile" {
  type        = string
  description = "lean is the launch default: no NAT, one 0.5 vCPU / 1 GB task, db.t4g.micro, one JSON app secret, no DNSSEC, no Performance Insights key. full is the previous design: one NAT, private tasks, desired count 2, db.t4g.small, four secret containers, DNSSEC, and a Performance Insights CMK."
  default     = "lean"

  validation {
    condition     = contains(["lean", "full"], var.cost_profile)
    error_message = "cost_profile must be lean or full."
  }
}

variable "multi_az" {
  type        = bool
  description = "RDS Multi-AZ. Off in both profiles. About $12 more per month on db.t4g.micro and about $23 on db.t4g.small."
  default     = false
}

variable "db_instance_class" {
  type        = string
  description = "RDS instance class when cost_profile is full. Lean always uses db.t4g.micro, so this cannot shrink the launch database."
  default     = "db.t4g.small"
}

variable "db_engine_version" {
  type        = string
  description = "RDS PostgreSQL version. Re-check 16.x before apply."
  default     = "16.8"
}

variable "task_cpu" {
  type        = number
  description = "Fargate CPU units when cost_profile is full. Lean always uses 512. 256 CPU with 512 MiB is a valid pair and is too small for .NET 9 Blazor Server."
  default     = 512
}

variable "task_memory" {
  type        = number
  description = "Fargate memory in MiB when cost_profile is full. Lean always uses 1024."
  default     = 1024
}

variable "desired_count" {
  type        = number
  description = "Running task count when cost_profile is full. Lean always runs 1 and autoscales to 2. There is no park flag in prod."
  default     = 2
}

variable "stripe_price_id" {
  type        = string
  description = "Stripe Price id passed to the app as configuration. Empty until Matthew sets it. Not a secret."
  default     = ""
}

variable "budget_limit_usd" {
  type        = string
  description = "Monthly AWS Budget cap in USD. Null uses 100 for lean and 250 for full. The budget pages. It does not stop resources."
  default     = null
}
