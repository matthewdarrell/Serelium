variable "name_prefix" {
  type        = string
  description = "Name prefix, for example budget-staging."
}

variable "vpc_id" {
  type        = string
  description = "VPC for the target group."
}

variable "public_subnet_ids" {
  type        = list(string)
  description = "Public subnets. The load balancer is in both zones."
}

variable "security_group_id" {
  type        = string
  description = "Load balancer security group."
}

variable "certificate_arn" {
  type        = string
  description = "Validated ACM certificate for the HTTPS listener."
}

variable "zone_id" {
  type        = string
  description = "Hosted zone that receives the alias record."
}

variable "hostname" {
  type        = string
  description = "Alias record name. Apex or staging hostname."
}

variable "deletion_protection" {
  type        = bool
  description = "True in prod. False in staging so a test environment can be destroyed."
}
