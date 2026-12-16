output "zone_id" {
  description = "Public hosted zone id. The alias record in the alb module uses it."
  value       = local.zone_id
}

output "name_servers" {
  description = "Delegation name servers. Empty when this environment does not create the zone. Matthew sets these at the registrar."
  value       = var.manage_zone ? aws_route53_zone.this[0].name_servers : []
}

output "certificate_arn" {
  description = "Validated ACM certificate ARN for the environment hostname."
  value       = aws_acm_certificate_validation.app.certificate_arn
}

output "hostname" {
  description = "Public hostname."
  value       = var.hostname
}
