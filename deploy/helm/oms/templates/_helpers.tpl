{{/* Common labels: include "oms.labels" (list $ "ordering") */}}
{{- define "oms.labels" -}}
{{- $root := index . 0 -}}
{{ include "oms.selector" (index . 1) }}
app.kubernetes.io/part-of: oms
app.kubernetes.io/version: {{ $root.Values.image.tag | quote }}
app.kubernetes.io/managed-by: {{ $root.Release.Service }}
helm.sh/chart: {{ $root.Chart.Name }}-{{ $root.Chart.Version }}
{{- end }}

{{- define "oms.selector" -}}
app.kubernetes.io/name: {{ . }}
app.kubernetes.io/instance: oms
{{- end }}

{{/* Image reference: include "oms.image" (list $ "ordering") */}}
{{- define "oms.image" -}}
{{- $root := index . 0 -}}
{{- $image := $root.Values.image -}}
{{- if $image.registry -}}{{ $image.registry }}/{{- end -}}{{ $image.repository }}/{{ index . 1 }}:{{ $image.tag }}
{{- end }}

{{/* A service's settings: the defaults merged with its own entry. Returns YAML; use with fromYaml. */}}
{{- define "oms.config" -}}
{{- $root := index . 0 -}}
{{- $own := index $root.Values.services (index . 1) | default dict -}}
{{- mergeOverwrite (deepCopy $root.Values.defaults) (deepCopy $own) | toYaml -}}
{{- end }}

{{/* Is the service scaled by KEDA (so neither the Deployment nor an HPA sets replicas)? */}}
{{- define "oms.kedaScaled" -}}
{{- $root := index . 0 -}}
{{- $cfg := index . 1 -}}
{{- if and $root.Values.keda.enabled $cfg.keda.enabled }}true{{ end -}}
{{- end }}

{{- define "oms.signingKeySecret" -}}
{{- .Values.identity.signingKey.existingSecret | default "oms-identity-signing-key" -}}
{{- end }}

{{/*
Environment for a .NET service container: include "oms.env" (list $ "ordering" $cfg false)
The last argument adds migration-only settings (the seed admin password never reaches the long-running container).
*/}}
{{- define "oms.env" -}}
{{- $root := index . 0 -}}
{{- $name := index . 1 -}}
{{- $cfg := index . 2 -}}
{{- $migrate := index . 3 -}}
{{- $infra := $root.Values.infra -}}
- name: ASPNETCORE_ENVIRONMENT
  value: {{ $root.Values.environment | quote }}
- name: OTEL_SERVICE_NAME
  value: {{ $name | quote }}
{{- with $root.Values.telemetry.otlpEndpoint }}
- name: OTEL_EXPORTER_OTLP_ENDPOINT
  value: {{ . | quote }}
{{- end }}
- name: POD_NAME
  valueFrom: { fieldRef: { fieldPath: metadata.name } }
- name: POD_NAMESPACE
  valueFrom: { fieldRef: { fieldPath: metadata.namespace } }
- name: OTEL_RESOURCE_ATTRIBUTES
  value: "k8s.pod.name=$(POD_NAME),k8s.namespace.name=$(POD_NAMESPACE)"
- name: Shutdown__Timeout
  {{- $t := int $root.Values.shutdown.timeoutSeconds }}
  value: {{ printf "%02d:%02d:%02d" (div $t 3600) (div (mod $t 3600) 60) (mod $t 60) | quote }}
- name: Auth__Authority
  value: "http://identity:8080"
- name: Auth__RequireHttpsMetadata
  value: "false" # in-cluster HTTP; TLS terminates at the edge
{{- if $cfg.database }}
- name: SQL_PASSWORD
  valueFrom: { secretKeyRef: { name: {{ $infra.sqlServer.passwordSecret.name }}, key: {{ $infra.sqlServer.passwordSecret.key }} } }
- name: ConnectionStrings__{{ $cfg.database }}
  value: {{ printf "Server=%s,%v;Database=%s;User Id=%s;Password=$(SQL_PASSWORD);TrustServerCertificate=True;Encrypt=True" $infra.sqlServer.host $infra.sqlServer.port $cfg.database $infra.sqlServer.user | quote }}
{{- end }}
{{- if $cfg.rabbitmq }}
- name: RABBITMQ_USER
  valueFrom: { secretKeyRef: { name: {{ $infra.rabbitmq.credentialsSecret.name }}, key: {{ $infra.rabbitmq.credentialsSecret.usernameKey }} } }
- name: RABBITMQ_PASSWORD
  valueFrom: { secretKeyRef: { name: {{ $infra.rabbitmq.credentialsSecret.name }}, key: {{ $infra.rabbitmq.credentialsSecret.passwordKey }} } }
- name: ConnectionStrings__RabbitMq
  value: {{ printf "amqp://$(RABBITMQ_USER):$(RABBITMQ_PASSWORD)@%s:%v" $infra.rabbitmq.host $infra.rabbitmq.port | quote }}
{{- end }}
{{- if $cfg.kafka }}
- name: ConnectionStrings__Kafka
  value: {{ $infra.kafka.bootstrapServers | quote }}
{{- end }}
{{- if $cfg.redis }}
- name: ConnectionStrings__Redis
  value: {{ $infra.redis.address | quote }}
{{- end }}
{{- if eq $name "identity" }}
- name: Identity__SigningKey__PrivateKeyPem
  valueFrom: { secretKeyRef: { name: {{ include "oms.signingKeySecret" $root }}, key: private-key.pem } }
{{- if and $migrate $root.Values.identity.seedAdmin.password }}
- name: Identity__SeedAdmin__Email
  value: {{ $root.Values.identity.seedAdmin.email | quote }}
- name: Identity__SeedAdmin__Password
  valueFrom: { secretKeyRef: { name: oms-identity-seed-admin, key: password } }
{{- end }}
{{- end }}
{{- if $cfg.gateway }}
{{- range $cluster, $svc := $root.Values.services }}
{{- if not $svc.gateway }}
- name: ReverseProxy__Clusters__{{ $cluster }}__Destinations__primary__Address
  value: {{ printf "http://%s:8080/" $cluster | quote }}
{{- end }}
{{- end }}
{{- range $i, $cidr := $root.Values.gateway.trustedProxies }}
- name: Gateway__TrustedProxies__{{ $i }}
  value: {{ $cidr | quote }}
{{- end }}
- name: Gateway__RateLimits__PerUser__PermitLimit
  value: {{ $root.Values.gateway.rateLimits.perUser | int64 | quote }}
- name: Gateway__RateLimits__Auth__PermitLimit
  value: {{ $root.Values.gateway.rateLimits.auth | int64 | quote }}
{{- end }}
{{- range $key, $value := $cfg.extraEnv }}
- name: {{ $key }}
  value: {{ $value | quote }}
{{- end }}
{{- end }}

{{/* Hardened container settings shared by every container in the chart. */}}
{{- define "oms.containerSecurity" -}}
allowPrivilegeEscalation: false
readOnlyRootFilesystem: true
capabilities: { drop: [ALL] }
{{- end }}
