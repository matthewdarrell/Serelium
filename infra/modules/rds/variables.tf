variable "name_prefix" {
  type        = string
  description = "Name prefix, for example budget-staging."
}

variable "instance_class" {
  type        = string
  description = "RDS instance class. Staging uses db.t4g.micro. Prod uses db.t4g.small."
}

variable "engine_version" {
  type        = string
  description = "RDS PostgreSQL version. Re-check the newest 16.x in standard support before the first apply."
  default     = "16.8"
}

variable "allocated_storage" {
  type        = number
  description = "gp3 storage in GiB."
  default     = 20
}

variable "subnet_ids" {
  type        = list(string)
  description = "Private subnet ids for the DB subnet group."
}

variable "security_group_id" {
  type        = string
  description = "Database security group. It allows 5432 only from the app group."
}

variable "deletion_protection" {
  type        = bool
  description = "True in prod. False in staging so a test environment can be destroyed."
}

variable "skip_final_snapshot" {
  type        = bool
  description = "True in staging. Prod takes a final snapshot on destroy."
}

variable "backup_retention_days" {
  type        = number
  description = "Automated backup retention. Point-in-time recovery is included."
  default     = 7
}
