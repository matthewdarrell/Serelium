variable "region" {
  type        = string
  description = "AWS region for the state bucket and lock table."
  default     = "us-east-1"
}

variable "state_bucket_name" {
  type        = string
  description = "Globally unique name for the Terraform state bucket. No default: a guessed name can collide with another account."

  validation {
    condition     = can(regex("^[a-z0-9][a-z0-9.-]{1,56}[a-z0-9]$", var.state_bucket_name))
    error_message = "state_bucket_name must be a valid S3 bucket name of at most 58 characters so the -logs bucket also fits."
  }
}

variable "lock_table_name" {
  type        = string
  description = "DynamoDB table used as the Terraform lock."
  default     = "budget-saas-tf-locks"
}

variable "s3_use_path_style" {
  type        = bool
  description = "Use path-style S3 addressing. Leave false for AWS. The LocalStack check passes true."
  default     = false
}
