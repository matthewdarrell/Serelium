output "identity_arn" {
  description = "SES identity ARN. The task role may send only as this identity."
  value       = local.identity_arn
}

output "dkim_tokens" {
  description = "Three Easy DKIM tokens. Empty when this environment does not manage SES."
  value       = var.manage ? aws_ses_domain_dkim.this[0].dkim_tokens : []
}

output "mail_from_domain" {
  description = "Custom MAIL FROM domain. DNS for it is created by the prod dns module."
  value       = "mail.${var.domain}"
}

output "domain" {
  description = "Verified domain."
  value       = var.domain
}
