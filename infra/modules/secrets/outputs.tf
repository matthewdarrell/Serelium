output "arns" {
  description = "Secret ARNs keyed by the budgetops name: database, stripe-secret, stripe-webhook, admin-bootstrap."
  value       = { for name, secret in aws_secretsmanager_secret.app : name => secret.arn }
}

output "names" {
  description = "Secret names keyed the same way as arns."
  value       = { for name, secret in aws_secretsmanager_secret.app : name => secret.name }
}
