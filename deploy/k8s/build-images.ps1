<#
.SYNOPSIS
  Builds the container images for every service, the gateway and the UI (oms/<name>:<tag>).
.EXAMPLE
  ./deploy/k8s/build-images.ps1                                   # local images for Docker Desktop's Kubernetes
  ./deploy/k8s/build-images.ps1 -Registry ghcr.io/acme -Tag 1.4.2 -Push
#>
param(
    [string] $Tag = "dev",
    [string] $Registry = "",
    [switch] $Push
)
# Not "Stop": Windows PowerShell turns docker/helm progress on stderr into errors. Exit codes are checked instead.
$ErrorActionPreference = "Continue"
$root = Resolve-Path "$PSScriptRoot/../.."
$prefix = if ($Registry) { "$Registry/oms" } else { "oms" }
$revision = (git -C $root rev-parse --short HEAD 2>$null)

$services = [ordered]@{
    identity  = "src/Services/Identity/Identity.Api"
    catalog   = "src/Services/Catalog/Catalog.Api"
    inventory = "src/Services/Inventory/Inventory.Api"
    ordering  = "src/Services/Ordering/Ordering.Api"
    payment   = "src/Services/Payment/Payment.Api"
    shipping  = "src/Services/Shipping/Shipping.Api"
    tracking  = "src/Services/Tracking/Tracking.Api"
    gateway   = "src/Gateway/Gateway.Api"
    ops       = "src/Tools/Oms.Ops"
}

foreach ($name in $services.Keys) {
    Write-Host "==> $prefix/${name}:$Tag" -ForegroundColor Cyan
    docker build -f "$root/deploy/docker/service.Dockerfile" `
        --build-arg "PROJECT=$($services[$name])" --build-arg "VERSION=$Tag" --build-arg "REVISION=$revision" `
        -t "$prefix/${name}:$Tag" $root
    if ($LASTEXITCODE -ne 0) { throw "Building $name failed" }
}

Write-Host "==> $prefix/web:$Tag" -ForegroundColor Cyan
docker build -f "$root/deploy/docker/web.Dockerfile" --build-arg "VERSION=$Tag" -t "$prefix/web:$Tag" $root
if ($LASTEXITCODE -ne 0) { throw "Building web failed" }

if ($Push) {
    foreach ($name in @($services.Keys) + "web") {
        docker push "$prefix/${name}:$Tag"
        if ($LASTEXITCODE -ne 0) { throw "Pushing $name failed" }
    }
}
