variable "name" {
  description = "Name of the PostgreSQL instance. The data volume is <name>-data."
  type        = string
  default     = "postgres"

  validation {
    condition     = can(regex("^[a-z][a-z0-9-]{0,50}$", var.name))
    error_message = "The name must be 1-51 lowercase letters, digits, or hyphens, and start with a letter."
  }
}

variable "ipv4_address" {
  description = "Static IPv4 address of the server. It must be in the subnet of the network and outside its DHCP range."
  type        = string

  validation {
    condition     = can(cidrnetmask("${var.ipv4_address}/32"))
    error_message = "Give one IPv4 address without a prefix length."
  }
}

variable "network" {
  description = "Managed Incus bridge network of the server."
  type        = string
  default     = "incusbr0"
}

variable "storage_pool" {
  description = "Incus storage pool of the data volume. A ZFS pool gives cheap snapshots."
  type        = string
  default     = "default"
}

variable "image" {
  description = "PostgreSQL 16 OCI image, with its registry host."
  type        = string
  default     = "docker.io/library/postgres:16-alpine"

  validation {
    condition     = can(regex("^[^/]+/.+$", var.image))
    error_message = "Give the image with its registry host, for example docker.io/library/postgres:16-alpine."
  }
}

variable "registry_remote" {
  description = "Name of the provider remote (protocol oci) of the registry host of the image."
  type        = string
  default     = "docker"
}

variable "volume_size" {
  description = "Optional quota of the data volume, for example 20GiB."
  type        = string
  default     = null
}

variable "snapshot_schedule" {
  description = "Optional snapshot schedule of the data volume, for example @daily or a cron expression."
  type        = string
  default     = null
}

variable "snapshot_expiry" {
  description = "Optional lifetime of the scheduled snapshots, for example 2w."
  type        = string
  default     = null
}
