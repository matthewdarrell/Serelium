variable "domain" {
  type        = string
  description = "Domain used as the SES identity. Prod manages it. Staging looks it up."
}

variable "manage" {
  type        = bool
  description = "Create the domain identity, DKIM, and MAIL FROM. Prod sets this true. Staging reads the existing identity."
}
