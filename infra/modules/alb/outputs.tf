output "dns_name" {
  description = "Load balancer DNS name."
  value       = aws_lb.this.dns_name
}

output "zone_id" {
  description = "Load balancer hosted zone id, used by the alias record."
  value       = aws_lb.this.zone_id
}

output "arn_suffix" {
  description = "Load balancer ARN suffix for CloudWatch dimensions."
  value       = aws_lb.this.arn_suffix
}

output "target_group_arn" {
  description = "Target group the ECS service registers tasks in."
  value       = aws_lb_target_group.web.arn
}

output "target_group_arn_suffix" {
  description = "Target group ARN suffix for the unhealthy-host alarm."
  value       = aws_lb_target_group.web.arn_suffix
}

output "https_listener_arn" {
  description = "HTTPS listener. The service is created only after this exists."
  value       = aws_lb_listener.https.arn
}
