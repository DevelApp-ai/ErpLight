# ErpLight monitoring artifacts (TDS v2.0 §4.10)

Metrics/traces flow: the host (PR #86) initializes OpenTelemetry from the
`Telemetry` config section — OTLP exporter to the CSA monitoring-namespace
collector (`http://otel-collector.monitoring.svc.cluster.local:4318`) plus an
in-pod Prometheus scrape endpoint on `:9464/metrics` (exposed via
`prometheus.io/*` pod annotations from `deploy/helm/erplight`). Health probe
calls (`/health*`) are recorded into the `ErpLight.Health` meter counters, so
kubelet probe failures are visible as metrics, not only as pod events.

This directory carries the monitoring-side artifacts as code:

- `prometheus/erplight-alerts.yaml` — PrometheusRule with the alerting set
  (down, readiness failing, pod restarts, p95 latency, 5xx, slow probes,
  plugin health). Metric names are matched with `__name__` regexes so the
  rules survive OTel exporter naming changes. Alertmanager routes the
  `ErpLightReadinessFailing` signal into the HM-9 health-event HarborChain
  (see `deploy/harbormaster/chains/`, issue #26).
- `grafana/erplight-overview.json` — Grafana dashboard (request rate, p95
  latency, 5xx, health-probe failures/duration, plugin health failures, pod
  restarts). Import into the CSA Grafana or provision via the dashboard
  provider sidecar.

Neither artifact is wired into the kustomize overlays; they are applied in the
`monitoring` namespace by the CSA monitoring stack (kube-prometheus-stack +
Grafana), same as the collector the host exports to.
