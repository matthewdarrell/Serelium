variable "name_prefix" {
  type        = string
  description = "Prefix for resource names, for example budget-staging."
}

variable "environment" {
  type        = string
  description = "staging or prod. Used in tags and the flow-log name."
}

variable "region" {
  type        = string
  description = "AWS region. Gateway endpoint service names are regional."
}

variable "vpc_cidr" {
  type        = string
  description = "VPC CIDR. Staging is 10.20.0.0/16. Prod is 10.30.0.0/16."
}

variable "azs" {
  type        = list(string)
  description = "Two availability zones. The single NAT gateway is placed in the first one."
  default     = ["us-east-1a", "us-east-1b"]

  validation {
    condition     = length(var.azs) == 2
    error_message = "Exactly two availability zones are required."
  }
}

variable "omit_nat" {
  type        = bool
  description = "When true, no NAT gateway is created and app tasks run in the public subnets with a task public IP. Lean sets this true in both environments. Full sets it false: private tasks and one NAT."
  default     = false
}

variable "flow_log_expiration_days" {
  type        = number
  description = "Days to keep VPC flow logs. Short on purpose so a quiet environment does not grow a log bill."
  default     = 14
}
