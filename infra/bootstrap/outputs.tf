output "state_bucket_name" {
  description = "Versioned, encrypted, private bucket for environment Terraform state."
  value       = aws_s3_bucket.state.id
}

output "lock_table_name" {
  description = "DynamoDB lock table referenced by the environment backend configs."
  value       = aws_dynamodb_table.locks.name
}

output "region" {
  description = "Region the backend config must use."
  value       = var.region
}

output "account_id" {
  description = "Account that owns the state bucket. Used to confirm a profile, not as a committed id."
  value       = data.aws_caller_identity.current.account_id
}
