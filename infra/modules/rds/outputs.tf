output "instance_identifier" {
  description = "DB instance identifier. budgetops snapshot and park commands use this name."
  value       = aws_db_instance.this.identifier
}

output "instance_arn" {
  description = "DB instance ARN for the operator IAM policy."
  value       = aws_db_instance.this.arn
}

output "endpoint" {
  description = "Hostname the connection string uses. The password is not in this output."
  value       = aws_db_instance.this.address
}

output "port" {
  description = "PostgreSQL port."
  value       = aws_db_instance.this.port
}

output "master_user_secret_arn" {
  description = "RDS-managed secret that holds the master password. Read it once with an admin identity, then store the connection string with budgetops secrets set database. The operator role cannot read it."
  value       = aws_db_instance.this.master_user_secret[0].secret_arn
}

output "db_name" {
  description = "Initial database name."
  value       = aws_db_instance.this.db_name
}

output "username" {
  description = "Master username. The password is not output."
  value       = aws_db_instance.this.username
}
