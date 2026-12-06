# ErpLight host container image (ghcr.io/develapp-ai/erplight-host), built by
# the image job in .github/workflows/ci-cd.yml (TDS v2.0 §4.11, milestone M13).
#
# The image is assembled from the prebuilt framework-dependent publish layout
# produced by CI (publish/container), so the build needs no NuGet credentials
# and no SDK inside the image layers (same pattern as PluginJobRunner).
#
# Configuration via environment variables:
#   ERPLIGHT_PLUGIN_DIRECTORY             absolute plugin folder (pinned below to
#                                        /app/plugins; PJR #21/#24 lesson)
#   ERPLIGHT_ALLOW_ANONYMOUS_HEALTH_PROBES "true"/"1" to exempt /health* from
#                                        authentication so Kubernetes probes
#                                        work (default-off, org G4)
#   ConnectionStrings__DefaultConnection   PostgreSQL DSN (or an OpenBao
#                                        template with {placeholder} tokens)
#   OpenBao__Enabled / OpenBao__Address /
#   OpenBao__KubernetesAuthRole            in-cluster secrets (TDS §4.2)
#   Jobs__Enabled / Outbox__AutoDispatch   background dispatch conventions
#
# Plugins are NOT baked into this image: they are staged into /app/plugins by
# the deployment (Helm chart PVC mount, deploy/helm/erplight) so module sets
# can vary per environment without rebuilding the host.
FROM mcr.microsoft.com/dotnet/aspnet:8.0
WORKDIR /app
COPY publish/container/ .
# The publish layout carries no plugins folder; create it so the plugin loader
# health check resolves an existing directory even before any PVC is mounted.
RUN mkdir -p /app/plugins
ENV ASPNETCORE_URLS=http://+:8080 \
    ERPLIGHT_PLUGIN_DIRECTORY=/app/plugins
EXPOSE 8080
# Non-root runtime: the aspnet base image ships the UID-1654 'app' user; the
# Helm chart's pod securityContext pins the same non-root contract.
USER app
ENTRYPOINT ["dotnet", "ERP.Host.dll"]
