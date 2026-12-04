<#
.SYNOPSIS
  Lists or replays dead letters from inside the cluster (ADR-0018), with the oms/ops image as a one-off pod.
  The brokers' in-cluster addresses (kafka:9092 is what Kafka advertises) and the RabbitMQ Secret are only
  usable from there.
.EXAMPLE
  ./deploy/k8s/replay.ps1 dlq list payment
  ./deploy/k8s/replay.ps1 dlq replay payment --max 50
  ./deploy/k8s/replay.ps1 dlt replay order-events
#>
[CmdletBinding(PositionalBinding = $false)]
param(
    [string] $Namespace = "oms",
    [string] $Image = "oms/ops:dev",
    [string] $PullPolicy = "IfNotPresent",
    [string] $RabbitMqSecret = "oms-infra-rabbitmq",
    [string] $KafkaBootstrap = "kafka:9092",
    [Parameter(ValueFromRemainingArguments = $true)] [string[]] $Command
)
# Not "Stop": Windows PowerShell turns kubectl's stderr into errors. The exit code is checked instead.
$ErrorActionPreference = "Continue"
if (-not $Command) { Get-Help $PSCommandPath -Examples; exit 2 }

$name = "oms-ops-$([guid]::NewGuid().ToString('N').Substring(0, 8))"
# Same hardening as every OMS pod (ADR-0017); credentials by Secret reference, composed by Kubernetes.
$overrides = @{
    apiVersion = "v1"
    spec       = @{
        automountServiceAccountToken = $false
        restartPolicy                = "Never"
        securityContext              = @{ runAsNonRoot = $true; seccompProfile = @{ type = "RuntimeDefault" } }
        containers                   = @(@{
                name            = "ops"
                image           = $Image
                imagePullPolicy = $PullPolicy
                args            = $Command
                env             = @(
                    @{ name = "RABBITMQ_USER"; valueFrom = @{ secretKeyRef = @{ name = $RabbitMqSecret; key = "username" } } },
                    @{ name = "RABBITMQ_PASSWORD"; valueFrom = @{ secretKeyRef = @{ name = $RabbitMqSecret; key = "password" } } },
                    @{ name = "ConnectionStrings__RabbitMq"; value = 'amqp://$(RABBITMQ_USER):$(RABBITMQ_PASSWORD)@rabbitmq:5672' },
                    @{ name = "ConnectionStrings__Kafka"; value = $KafkaBootstrap }
                )
                securityContext = @{ allowPrivilegeEscalation = $false; readOnlyRootFilesystem = $true; capabilities = @{ drop = @("ALL") } }
                resources       = @{ requests = @{ cpu = "50m"; memory = "64Mi" }; limits = @{ memory = "256Mi" } }
            })
    }
} | ConvertTo-Json -Depth 10 -Compress

# Windows PowerShell (before 7.3) strips the double quotes inside native arguments unless they are escaped.
if ($PSVersionTable.PSVersion -lt [version]"7.3") { $overrides = $overrides -replace '"', '\"' }

# Run, wait, then read the logs: attaching (-i) races a short-lived container and can lose its output.
kubectl -n $Namespace run $name --image $Image --restart Never "--overrides=$overrides" | Out-Null
if ($LASTEXITCODE -ne 0) { exit 1 }
try {
    $deadline = (Get-Date).AddMinutes(30)
    do {
        Start-Sleep -Seconds 1
        $phase = kubectl -n $Namespace get pod $name -o "jsonpath={.status.phase}"
    } while ($phase -notin @("Succeeded", "Failed") -and (Get-Date) -lt $deadline)

    kubectl -n $Namespace logs $name
    $code = kubectl -n $Namespace get pod $name -o "jsonpath={.status.containerStatuses[0].state.terminated.exitCode}"
    if ($phase -notin @("Succeeded", "Failed")) { Write-Warning "Gave up waiting for pod $name ($phase)"; $code = 1 }
}
finally {
    kubectl -n $Namespace delete pod $name --wait=false | Out-Null
}
exit [int]$code
