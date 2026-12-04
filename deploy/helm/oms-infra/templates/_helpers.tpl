{{- define "oms-infra.labels" -}}
app.kubernetes.io/part-of: oms-infra
app.kubernetes.io/managed-by: {{ .Release.Service }}
helm.sh/chart: {{ .Chart.Name }}-{{ .Chart.Version }}
{{- end }}

{{/* Selector labels for one component: include "oms-infra.selector" "kafka" */}}
{{- define "oms-infra.selector" -}}
app.kubernetes.io/name: {{ . }}
app.kubernetes.io/instance: oms-infra
{{- end }}

{{/* A PVC template for a StatefulSet: include "oms-infra.volumeClaim" (list $ "data" "2Gi") */}}
{{- define "oms-infra.volumeClaim" -}}
{{- $root := index . 0 -}}
- metadata:
    name: {{ index . 1 }}
  spec:
    accessModes: [ReadWriteOnce]
    {{- with $root.Values.storageClassName }}
    storageClassName: {{ . }}
    {{- end }}
    resources:
      requests:
        storage: {{ index . 2 }}
{{- end }}
