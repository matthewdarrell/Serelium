output "vpc_id" {
  description = "VPC id."
  value       = aws_vpc.this.id
}

output "public_subnet_ids" {
  description = "Public subnets for the load balancer and the NAT gateway."
  value       = aws_subnet.public[*].id
}

output "private_subnet_ids" {
  description = "Private subnets for tasks (baseline) and RDS."
  value       = aws_subnet.private[*].id
}

output "app_subnet_ids" {
  description = "Subnets the ECS service uses. Public only when omit_nat is true."
  value       = var.omit_nat ? aws_subnet.public[*].id : aws_subnet.private[*].id
}

output "assign_public_ip" {
  description = "True only for the staging no-NAT variant, so tasks can reach the internet gateway."
  value       = var.omit_nat
}

output "alb_security_group_id" {
  description = "Security group on the public load balancer."
  value       = aws_security_group.alb.id
}

output "app_security_group_id" {
  description = "Security group on the app tasks."
  value       = aws_security_group.app.id
}

output "rds_security_group_id" {
  description = "Security group on the database."
  value       = aws_security_group.rds.id
}
