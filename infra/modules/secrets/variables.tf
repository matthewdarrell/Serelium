variable "name_prefix" {
  type        = string
  description = "Name prefix, for example budget-staging. Secret names are prefix/name."
}

variable "consolidated" {
  type        = bool
  description = "Lean default. One JSON secret budget-<env>/app holds database, stripe-secret, stripe-webhook, and admin-bootstrap. Full uses four containers so one value can be replaced without the others."
  default     = true
}

variable "recovery_window_in_days" {
  type        = number
  description = "Days Secrets Manager keeps a deleted secret. Seven matches the shortest window AWS allows on a real account."
  default     = 7
}
