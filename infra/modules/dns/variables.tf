variable "domain" {
  type        = string
  description = "Apex domain Matthew owns, for example the domain he registers. No default."
}

variable "hostname" {
  type        = string
  description = "Name on the ACM certificate and the alias record. The apex for prod, staging.<domain> for staging."
}

variable "manage_zone" {
  type        = bool
  description = "Create the public hosted zone. Prod sets this true. Staging looks the zone up by domain name."
}

variable "manage_ses_records" {
  type        = bool
  description = "Create DKIM, SPF, DMARC, and MAIL FROM records. Prod sets this true."
}

variable "enable_dnssec" {
  type        = bool
  description = "Sign the hosted zone. Full prod only. The asymmetric KMS key is about $1 per month and cannot rotate. Lean leaves this off, so the registrar does not need a DS record."
  default     = false
}

variable "enable_query_logs" {
  type        = bool
  description = "Route 53 query logs kept 365 days. Full prod only. Lean leaves this off."
  default     = false
}

variable "dkim_tokens" {
  type        = list(string)
  description = "Easy DKIM tokens from the ses module. Empty when manage_ses_records is false."
  default     = []
}

variable "mail_from_domain" {
  type        = string
  description = "Custom MAIL FROM host, for example mail.example.com. Required when manage_ses_records is true."
  default     = ""
}

variable "alert_email" {
  type        = string
  description = "Address published in the DMARC rua tag. The same address receives budget and alarm mail."
}

variable "region" {
  type        = string
  description = "Region used in the SES feedback SMTP hostname."
}
