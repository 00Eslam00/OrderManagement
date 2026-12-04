<#
.SYNOPSIS
  Installs (or upgrades) the dev infrastructure and the OMS into the current kube context, then waits until
  everything is ready. Meant for Docker Desktop's Kubernetes (kubeadm mode, which uses local Docker images).
.EXAMPLE
  ./deploy/k8s/build-images.ps1; ./deploy/k8s/deploy.ps1
#>
param(
    [string] $Namespace = "oms",
    [string] $Tag = "dev",
    [switch] $SkipInfra
)
$ErrorActionPreference = "Stop"
$charts = Resolve-Path "$PSScriptRoot/../helm"

Write-Host "Context: $(kubectl config current-context)" -ForegroundColor Cyan
kubectl create namespace $Namespace --dry-run=client -o yaml | kubectl apply -f - | Out-Null

if (-not $SkipInfra) {
    Write-Host "==> oms-infra" -ForegroundColor Cyan
    helm upgrade --install oms-infra "$charts/oms-infra" --namespace $Namespace --wait --timeout 10m
    if ($LASTEXITCODE -ne 0) { throw "Installing oms-infra failed" }
}

Write-Host "==> oms" -ForegroundColor Cyan
helm upgrade --install oms "$charts/oms" --namespace $Namespace `
    -f "$charts/oms/values-local.yaml" --set "image.tag=$Tag" --wait --timeout 10m
if ($LASTEXITCODE -ne 0) {
    kubectl -n $Namespace get pods
    throw "Installing oms failed; see 'kubectl -n $Namespace describe pod <name>' and 'kubectl -n $Namespace logs <pod> -c migrate'"
}

kubectl -n $Namespace get pods
Write-Host ""
Write-Host "UI:      http://localhost:5173" -ForegroundColor Green
Write-Host "API:     http://localhost:5100" -ForegroundColor Green
Write-Host "Tools:   ./deploy/k8s/port-forward.ps1 (Grafana, Jaeger, Seq, RabbitMQ)" -ForegroundColor Green
