variable "manage" {
  type        = bool
  description = "Create the shared budget-app repository. Exactly one environment (prod) sets this true. The other reads the repository by name."
}
