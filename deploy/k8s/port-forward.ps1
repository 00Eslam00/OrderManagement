<#
.SYNOPSIS
  Forwards the dev tools in the cluster to the same localhost ports as docker compose. Ctrl+C stops them all.
#>
param([string] $Namespace = "oms")
$forwards = @(
    @{ Service = "grafana";  Ports = "3000:3000" },
    @{ Service = "jaeger";   Ports = "16686:16686" },
    @{ Service = "seq";      Ports = "5341:80" },
    @{ Service = "rabbitmq"; Ports = "15672:15672" },
    @{ Service = "prometheus"; Ports = "9090:9090" }
)
$jobs = foreach ($f in $forwards) {
    Start-Job -Name $f.Service -ScriptBlock { param($ns, $svc, $ports) kubectl -n $ns port-forward "svc/$svc" $ports } `
        -ArgumentList $Namespace, $f.Service, $f.Ports
    Write-Host "$($f.Service): http://localhost:$($f.Ports.Split(':')[0])"
}
try { Wait-Job $jobs | Out-Null } finally { $jobs | Stop-Job -PassThru | Remove-Job }
