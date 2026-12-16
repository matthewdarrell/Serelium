variable "name_prefix" {
  type        = string
  description = "Name prefix, for example budget-staging. Secret names are prefix/name."
}

variable "recovery_window_in_days" {
  type        = number
  description = "Days Secrets Manager keeps a deleted secret. Seven matches the shortest window AWS allows on a real account."
  default     = 7
}
