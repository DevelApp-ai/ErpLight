using Elsa.Extensions;
using Elsa.Workflows.Management;
using ERP.Host.Components;
using ERP.Host.Data;
using ERP.Host.Models.Auth;
using ERP.Host.Services;
using ERP.Host.Services.Auth;
using ERP.Host.Services.Compliance;
using ERP.Host.Services.Identity;
using ERP.Host.Services.Jobs;
using ERP.Host.Services.Modeling;
using ERP.Host.Services.Observability;
using ERP.Host.Services.OpenBao;
using ERP.Host.Services.Persistence;
using ERP.Host.Services.Postmaster;
using ERP.Host.Services.AiTools;
using ERP.Host.Services.Knowledge;
using ERP.Host.Services.Resilience;
using ERP.Host.Services.SchemaRegistry;
using ERP.Host.Services.Workflows;
using ERP.SharedKernel.Approvals;
using ERP.SharedKernel.Configuration;
using ERP.SharedKernel.Contracts;
using ERP.SharedKernel.Contracts.Auth;
using ERP.SharedKernel.Events;
using ERP.SharedKernel.Events.Outbox;
using ERP.SharedKernel.Jobs;
using ERP.SharedKernel.Legal;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.IdentityModel.Tokens;
using Quartz;
using System.Security.Claims;
using System.Text;

var builder = WebApplication.CreateBuilder(args);

// Identity options (TDS v2.0 §4.2, milestone M3): Zitadel for login when
// Zitadel:Authority is set (unmodified upstream image in K8s, org decision #70);
// OpenBao for secrets when OpenBao:Enabled is set (fail-fast when enabled).
var zitadelOptions = builder.Configuration.GetSection(ZitadelOptions.SectionName).Get<ZitadelOptions>() ?? new ZitadelOptions();
var openBaoOptions = builder.Configuration.GetSection(OpenBaoOptions.SectionName).Get<OpenBaoOptions>() ?? new OpenBaoOptions();
var postmasterOptions = builder.Configuration.GetSection(PostmasterOptions.SectionName).Get<PostmasterOptions>() ?? new PostmasterOptions();
// Knowledge Activation host surface (TDS v3.0 sections 6.9 and 9.3,
// milestone M24 part 4): the assistant suite is strictly opt-in (org
// decision #111: temporary feature flags for incomplete functionality,
// production default off), so CI and test hosts keep the pre-M24 shape.
var knowledgeOptions = builder.Configuration.GetSection(KnowledgeOptions.SectionName).Get<KnowledgeOptions>() ?? new KnowledgeOptions();

// Add services to the container.
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();
// Health checks (TDS v2.0 §4.11, milestone M13): /health/live stays DB-free
// (process + plugin loader), /health/ready gates on the database + plugin
// system (+ the identity/secrets backends registered below when configured),
// and /health keeps the aggregate view.
builder.Services.AddHealthChecks()
    .AddCheck<PluginSystemHealthCheck>("plugin_system_readiness", tags: new[] { "ready" })
    .AddCheck<PluginLoaderHealthCheck>("plugin_loader", tags: new[] { "live" })
    .AddCheck<DatabaseHealthCheck>("database", tags: new[] { "ready" });

// Merged OpenAPI (TDS v2.0 §4.1, R3, milestone M9): a single document at
// GET /swagger/v1/swagger.json covering the host and every contributed
// plugin endpoint.
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

// Identity/secrets readiness checks (TDS v2.0 §4.2, milestone M3), registered only
// when the respective backend is configured.
if (zitadelOptions.IsConfigured)
{
    builder.Services.AddSingleton(zitadelOptions);
    AddExternalCallResilience(builder.Services.AddHttpClient<ZitadelHealthCheck>(), "zitadel"); // PRT-2 (#53)
    builder.Services.AddHealthChecks().AddCheck<ZitadelHealthCheck>("zitadel", tags: new[] { "ready" });
}
if (openBaoOptions.Enabled)
{
    AddExternalCallResilience(builder.Services.AddHttpClient<OpenBaoHealthCheck>(), "openbao"); // PRT-2 (#53)
    builder.Services.AddHealthChecks().AddCheck<OpenBaoHealthCheck>("openbao", tags: new[] { "ready" });
}

// Register core services
builder.Services.AddSingleton<PluginManager>();
builder.Services.AddSingleton<PersistenceMigrationService>();
builder.Services.AddSingleton<IEventPublisher, EventPublisher>();
builder.Services.AddHttpContextAccessor();
builder.Services.AddSingleton<ICorrelationIdService, CorrelationIdService>();
builder.Services.AddSingleton<ResilienceService>(); // PRT-2 (#53): retry/timeout/circuit-breaker building blocks
// OpenTelemetry (TDS v2.0 §4.10, milestone M13): providers are built from the
// Telemetry config section (no-op when Telemetry:Enabled is false; exporters
// activate only when their endpoints are configured). Singletons so the DI
// container disposes the providers on shutdown (TelemetryService : IDisposable).
builder.Services.AddSingleton<TelemetryService>();
builder.Services.AddSingleton<HealthMetricsService>();

// Add Identity and Authentication
builder.Services.AddIdentity<IdentityUser, IdentityRole>(options =>
{
    options.SignIn.RequireConfirmedAccount = false;
    options.Password.RequireDigit = true;
    options.Password.RequireLowercase = true;
    options.Password.RequireUppercase = true;
    options.Password.RequireNonAlphanumeric = true;
    options.Password.RequiredLength = 8;
    options.User.RequireUniqueEmail = true;
})
.AddEntityFrameworkStores<ApplicationDbContext>()
.AddDefaultTokenProviders();

// Configure JWT settings (local development scheme)
builder.Services.Configure<JwtSettings>(builder.Configuration.GetSection("Jwt"));

// Add authentication: the local JWT scheme is always registered; the ZitadelJwt
// scheme plus the urn:zitadel:iam:org:project:roles claims transformation are
// registered when Zitadel is configured. Default scheme: ZitadelJwt when
// configured, LocalJwt otherwise.
builder.Services.AddErpLightAuthentication(builder.Configuration, options =>
{
    var jwtSettings = builder.Configuration.GetSection("Jwt").Get<JwtSettings>() ?? new JwtSettings();
    options.TokenValidationParameters = new TokenValidationParameters
    {
        ValidateIssuerSigningKey = true,
        IssuerSigningKey = new SymmetricSecurityKey(Encoding.ASCII.GetBytes(jwtSettings.Key)),
        ValidateIssuer = true,
        ValidIssuer = jwtSettings.Issuer,
        ValidateAudience = true,
        ValidAudience = jwtSettings.Audience,
        ValidateLifetime = true,
        ClockSkew = TimeSpan.Zero
    };
});

// Add authorization
builder.Services.AddAuthorization(options =>
{
    // Define policies
    options.AddPolicy("RequireAdmin", policy => policy.RequireRole("Admin"));
    options.AddPolicy("RequireManager", policy => policy.RequireRole("Admin", "Manager"));

    // Default fallback policy - require authentication for API endpoints
    // Note: Razor pages use their own [Authorize] attribute
});

// Register auth services
builder.Services.AddScoped<AuthService>();
builder.Services.AddScoped<JwtAuthService>();
builder.Services.AddScoped<IAuthService>(sp => sp.GetRequiredService<AuthService>());

// OpenBao secrets (TDS v2.0 §4.2, milestone M3): when enabled, log in with the
// workload's Kubernetes service-account token and fill the {placeholders} in
// the connection-string template from the erplight/host/db secret. Fail-fast: a
// partially resolved secret must never reach the database layer.
string? openBaoConnectionString = null;
if (openBaoOptions.Enabled)
{
    builder.Services.AddSingleton(openBaoOptions);
    AddExternalCallResilience(builder.Services.AddHttpClient<IOpenBaoClient, OpenBaoClient>(), "openbao"); // PRT-2 (#53)

    using var bootstrapHttp = new HttpClient();
    IOpenBaoClient bootstrapClient = new OpenBaoClient(bootstrapHttp, openBaoOptions, NullLogger<OpenBaoClient>.Instance);
    var template = builder.Configuration.GetConnectionString("DefaultConnection")
        ?? "Host=localhost;Port=5432;Database=erplight;Username=postgres;Password=postgres";
    var dbSecret = await bootstrapClient.ReadKvSecretAsync($"{openBaoOptions.PathPrefix}/host/db");
    openBaoConnectionString = OpenBaoSecrets.FillPlaceholders(template, dbSecret);
}

// Connection string for the application database. PostgreSQL is the
// org-standard database (TDS v2.0 §4.3, milestone M4; PluginJobRunner #29).
var connectionString = openBaoConnectionString
    ?? builder.Configuration.GetConnectionString("DefaultConnection")
    ?? "Host=localhost;Port=5432;Database=erplight;Username=postgres;Password=postgres";

// Add DbContext for Identity.
builder.Services.AddDbContext<ApplicationDbContext>(options => options.UseNpgsql(connectionString));

// Outbox event bus (TDS v2.0 §4.6, milestone M8): integration events are
// persisted in the outbox schema of the application database and delivered
// by a background dispatcher to in-process integration handlers and (M12)
// to external adapters such as the Postmaster transport. AutoDispatch
// follows the Persistence:AutoMigrate convention: off in Development and
// tests unless explicitly enabled, on elsewhere.
var outboxAutoDispatch = builder.Configuration.GetValue<bool?>("Outbox:AutoDispatch")
    ?? !builder.Environment.IsDevelopment();
builder.Services.AddDbContext<OutboxDbContext>(options => options.UseNpgsql(connectionString));
builder.Services.AddErpLightOutbox(options => options.AutoDispatch = outboxAutoDispatch);

// Schema registry (TDS v3.0 sections 4.3 and 4.4, milestone M15): the host
// owns the schema.registry / schema.activation tables, composes effective
// schemas with the ERP.SchemaRegistry package, serves them under
// /api/schema-registry, and validates write-path documents against them.
// The effective-schema cache is a singleton shared across scopes, dropped
// eagerly on writes here and by the schema.updated outbox event on every
// replica.
builder.Services.AddDbContext<SchemaRegistryDbContext>(options => options.UseNpgsql(connectionString));
builder.Services.AddSingleton<EffectiveSchemaCache>();
builder.Services.AddScoped<ISchemaRegistryService, SchemaRegistryService>();
builder.Services.AddScoped<IIntegrationEventHandler<SchemaUpdatedEvent>, SchemaCacheInvalidationHandler>();

// Modeling primitives (TDS v3.0 section 6, milestone M16): the host owns
// the storage and service layer for the primitive families: taxonomy
// categories (ltree paths), party relationships and contact mechanisms,
// registered status transition tables, field-level data ownership, and
// contracts and obligations. The rule engines live in the
// ERP.ModelingPrimitives package; the services delegate to them and
// emit outbox events for transition side effects and propagation plans.
builder.Services.AddDbContext<ModelingDbContext>(options => options.UseNpgsql(connectionString));
builder.Services.AddScoped<ITaxonomyService, TaxonomyService>();
builder.Services.AddScoped<IRelationshipService, RelationshipService>();
builder.Services.AddScoped<IContactMechanismService, ContactMechanismService>();
builder.Services.AddScoped<IStatusService, StatusService>();
builder.Services.AddScoped<IDataOwnershipService, DataOwnershipService>();
builder.Services.AddScoped<IContractService, ContractService>();

// Decision tables (TDS v3.0 section 6.7, milestone M17): tier T2 decision
// logic as versioned registry data in rules.decision_table, resolved with
// the tenant overlay and evaluated through the primitives evaluator with
// the why-panel trace.
builder.Services.AddScoped<IDecisionTableService, DecisionTableService>();

// Compliance (TDS v3.0 section 10, milestone M18): the GDPR data map
// generated from the schema registry annotations, the tenant-scoped
// audit store, the retention policy table with clock resolution, and
// the erasure drill over the M16 party surfaces. The primitives live
// in the ERP.Compliance package; the services persist in the compliance
// schema and publish SubjectErasedEvent so the secondary stores purge
// their copies of the erased subject.
builder.Services.AddDbContext<ComplianceDbContext>(options => options.UseNpgsql(connectionString));
builder.Services.AddScoped<IAuditService, AuditService>();
builder.Services.AddScoped<IDataMapService, DataMapService>();
builder.Services.AddScoped<IRetentionService, RetentionService>();
builder.Services.AddScoped<IErasureService, ErasureService>();

// NIS2/DORA/AI registers (TDS v3.0 sections 10.2 to 10.4, milestone
// M18 part 3): the incident, risk, ICT services and AI register
// services, all writing through the audit surface above.
builder.Services.AddScoped<IIncidentService, IncidentService>();
builder.Services.AddScoped<IRiskRegisterService, RiskRegisterService>();
builder.Services.AddScoped<IIctRegisterService, IctRegisterService>();
builder.Services.AddScoped<IAiRegisterService, AiRegisterService>();
builder.Services.AddScoped<ICompliancePackService, CompliancePackService>();

// DORA deep pack (TDS v3.0 section 10.3, milestone M20 part 3): the
// resilience-testing records and the DORA register export over the
// M18 registers.
builder.Services.AddScoped<IResilienceTestService, ResilienceTestService>();
builder.Services.AddScoped<IDoraRegisterService, DoraRegisterService>();

// Elsa Workflows spike (TDS v3.0 section 6.7, milestone M17): tier T3
// process orchestration on Elsa 3.11. When Workflows:Enabled is on, the
// host registers Elsa on its in-memory stores with the tenant workflow
// catalog provider, its materializer, and the outbox handler that resumes
// or starts the decision table review workflows. Durable EF Core
// PostgreSQL persistence is a rollout item: Elsa.Persistence.EFCore.
// PostgreSql 3.11.1 requires Npgsql.EntityFrameworkCore.PostgreSQL
// 9.0.4, so it lands with the solution's EF Core 9 upgrade (snippet in
// docs/M17-Elsa-Spike-Report.md). Off by default for the spike, so CI and
// test hosts keep the pre-M17 shape.
if (builder.Configuration.GetValue("Workflows:Enabled", false))
{
    builder.Services.AddElsa(elsa =>
    {
        elsa.UseWorkflowManagement();
        elsa.UseWorkflowRuntime();
        elsa.AddActivity<RecordEvidenceActivity>();
        elsa.AddActivity<WaitOutboxEventActivity>();
        elsa.AddActivity<WaitApprovalDecisionActivity>();
        elsa.AddActivity<WaitObligationFulfillmentActivity>();
        // The knowledge answer activity only joins the registry while the
        // knowledge surface is enabled (feature flag default off, decision
        // #111), so disabled hosts keep the exact pre-M24 activity set.
        if (knowledgeOptions.Enabled)
        {
            elsa.AddActivity<AnswerKnowledgeQuestionActivity>();
        }
    });
    builder.Services.AddWorkflowsProvider<TenantWorkflowProvider>();
    builder.Services.AddScoped<IWorkflowMaterializer, CatalogWorkflowMaterializer>();
    builder.Services.AddSingleton<WorkflowEvidenceCollector>();
    builder.Services.AddSingleton<ITenantWorkflowCatalog, InMemoryWorkflowCatalog>();
    builder.Services.AddScoped<IIntegrationEventHandler<DecisionTableUpdatedEvent>, DecisionTableWorkflowTriggerHandler>();

    // Approval flow (TDS v3.0 section 6.7, milestone M17): the IApprovalFlow
    // seam from SharedKernel, implemented over Elsa: the provider imports
    // the approval workflow with its materializer, the ticket store is the
    // ledger behind the seam, and the flow starts and resumes the run
    // carrying the human task.
    builder.Services.AddWorkflowsProvider<ApprovalWorkflowProvider>();
    builder.Services.AddScoped<IWorkflowMaterializer, ApprovalWorkflowMaterializer>();
    builder.Services.AddSingleton<ApprovalTicketStore>();
    builder.Services.AddScoped<IApprovalFlow, ElsaApprovalFlow>();

    // Obligation monitoring flow (TDS v3.0 section 6.7, milestone M17):
    // the IObligationFlow seam from SharedKernel, implemented over Elsa
    // on top of the M16 obligation register: the provider imports the
    // obligation monitoring workflow with its materializer, the watch
    // store is the ledger behind the seam, and the flow starts and
    // resumes the run carrying the human task. Confirming a fulfillment
    // closes the register entry, so the due-obligation query and the
    // watch surface never disagree.
    builder.Services.AddWorkflowsProvider<ObligationWorkflowProvider>();
    builder.Services.AddScoped<IWorkflowMaterializer, ObligationWorkflowMaterializer>();
    builder.Services.AddSingleton<ObligationWatchStore>();
    builder.Services.AddScoped<IObligationFlow, ElsaObligationFlow>();

    // Knowledge answer workflow (TDS v3.0 sections 6.9 and 9.3,
    // milestone M24 part 4): the tier 1 question answering flow runs
    // on Elsa while the knowledge surface is enabled: the provider
    // imports the knowledge answer workflow, the materializer rebuilds
    // it on a cold start or reload, and the in-memory answer store is
    // the ledger behind the MCP tool surface (the store is registered
    // here because the tool execution service resolves it). The
    // activity itself joins the Elsa registry inside the AddElsa
    // lambda above.
    if (knowledgeOptions.Enabled)
    {
        builder.Services.AddWorkflowsProvider<KnowledgeWorkflowProvider>();
        builder.Services.AddScoped<IWorkflowMaterializer, KnowledgeWorkflowMaterializer>();
        builder.Services.AddSingleton<KnowledgeAnswerStore>();
        builder.Services.AddSingleton(AiToolRegistry.CreateDefault());
        builder.Services.AddScoped<AiToolPermissionService>();
        builder.Services.AddScoped<AiToolExecutionService>();
    }
}

// Timed jobs (TDS v2.0 §4.7, milestone M12; org decision #89): the
// PJR-aligned job ledger and dispatcher live in SharedKernel; Quartz.NET
// drives cron/interval schedules whose fires emit pending Job rows via
// QuartzEmissionJob. Enabled follows the outbox convention: off in
// Development and tests unless explicitly enabled, on elsewhere. The
// Quartz runtime is only wired when jobs are enabled so test hosts keep
// the pre-M12 service shape (Quartz's scheduler registry is
// process-global, which collides across sequentially built test hosts).
var jobsEnabled = builder.Configuration.GetValue<bool?>("Jobs:Enabled")
    ?? !builder.Environment.IsDevelopment();
builder.Services.AddDbContext<JobDbContext>(options => options.UseNpgsql(connectionString));
builder.Services.AddOptions<JobsOptions>().Bind(builder.Configuration.GetSection(JobsOptions.SectionName));
builder.Services.AddErpLightJobs(options => options.Enabled = jobsEnabled);
if (jobsEnabled)
{
    builder.Services.AddQuartz();
    builder.Services.AddQuartzHostedService(options => options.WaitForJobsToComplete = false);
    builder.Services.AddSingleton<QuartzJobScheduler>();
    builder.Services.AddSingleton<IHostedService>(serviceProvider =>
        serviceProvider.GetRequiredService<QuartzJobScheduler>());
}

// Postmaster transport (TDS v2.0 §4.6 leg 3, milestone M12), strictly
// opt-in: when enabled and configured, dispatched integration events are
// published to Postmaster service-to-group messages and inbound messages
// are consumed over the SignalR hub and routed to plugin processors.
builder.Services.Configure<PostmasterOptions>(builder.Configuration.GetSection(PostmasterOptions.SectionName));
if (postmasterOptions.IsConfigured)
{
    AddExternalCallResilience(builder.Services.AddHttpClient<PostmasterTransport>(), "postmaster") // PRT-2 (#53)
        .ConfigureHttpClient(client =>
        {
            client.BaseAddress = new Uri(postmasterOptions.BaseUrl.TrimEnd('/') + "/");
            client.Timeout = TimeSpan.FromSeconds(30);
        });
    builder.Services.AddScoped<IOutboxExternalPublisher>(serviceProvider =>
        serviceProvider.GetRequiredService<PostmasterTransport>());
    builder.Services.AddSingleton<IPostmasterHubConnection>(_ =>
        new SignalRPostmasterHubConnection(postmasterOptions));
    builder.Services.AddSingleton<PostmasterConsumerService>();
    builder.Services.AddSingleton<IHostedService>(serviceProvider =>
        serviceProvider.GetRequiredService<PostmasterConsumerService>());
}

// Add logging
builder.Services.AddLogging();

// Initialize plugin system BEFORE building the app
var tempServiceProvider = builder.Services.BuildServiceProvider();
var pluginManager = tempServiceProvider.GetRequiredService<PluginManager>();
// Plugin directory (TDS v2.0 §4.11, milestone M13): the
// ERPLIGHT_PLUGIN_DIRECTORY environment variable wins, then the
// PluginSettings:Directory configuration key, then ./plugins relative to the
// content root; the resolved path is always absolute (PluginJobRunner #21
// lesson: relative plugin paths crashlooped containers in v1.0.4).
var pluginsDirectory = PluginDirectoryResolver.Resolve(builder.Configuration, builder.Environment.ContentRootPath);
await pluginManager.DiscoverAndLoadPluginsAsync(pluginsDirectory);

// Configure plugin services BEFORE building the app
foreach (var plugin in pluginManager.LoadedPlugins)
{
    try
    {
        plugin.ConfigureServices(builder.Services);
    }
    catch (Exception ex)
    {
        var logger = tempServiceProvider.GetRequiredService<ILogger<Program>>();
        logger.LogError(ex, "Failed to configure services for plugin {ModuleId}", plugin.ModuleId);
    }
}

// Register the configured plugin manager as singleton
builder.Services.AddSingleton(pluginManager);

// Per-plugin authorization policies (TDS v2.0 §4.1, milestone M9): every
// loaded plugin gets policy Plugin-{module} (authenticated user) required
// by its contributed API endpoints. Resolved lazily so the final
// plugin-manager registration applies.
builder.Services.AddPluginApiPolicies();

// Knowledge Activation host wiring (TDS v3.0 sections 6.9 and 9.3,
// milestone M24 part 4): registered AFTER the plugin loop so the host
// overlays win over the plugin defaults: the Mistral or local
// OpenAI-compatible synthesis providers replace the plugin's
// deterministic provider through the DispatchProxy bridge, and the
// plugin's answer service is re-registered with the configured
// grounding threshold. Strictly opt-in (#111); without the
// KnowledgeActivation plugin the surface fails closed at invocation.
if (knowledgeOptions.Enabled)
{
    KnowledgeStartup.ConfigureKnowledge(builder.Services, knowledgeOptions, pluginManager);
}

var app = builder.Build();

// Build the OTel meter/tracer providers before serving traffic (no-op when
// Telemetry:Enabled is false; OTLP/Prometheus activate only when configured).
app.Services.GetRequiredService<TelemetryService>().Initialize();

// Run startup migrations (TDS v2.0 §4.3, milestone M4). Persistence:AutoMigrate
// defaults to true outside Development; set it to false in Development and in
// tests. Fail-fast: a partially migrated database must never serve traffic.
var autoMigrate = builder.Configuration.GetValue<bool?>("Persistence:AutoMigrate")
    ?? !app.Environment.IsDevelopment();
if (autoMigrate)
{
    using var migrationScope = app.Services.CreateScope();
    var migrator = migrationScope.ServiceProvider.GetRequiredService<PersistenceMigrationService>();
    var migrationPluginManager = migrationScope.ServiceProvider.GetRequiredService<PluginManager>();
    await migrator.MigrateAllAsync(migrationPluginManager.LoadedPlugins);
}

// Knowledge assistant AI register entry (TDS v3.0 section 10.4,
// milestone M24 part 4): while the knowledge surface is enabled, the
// assistant capability is recorded in the M18 AI register as a
// transparency-tier capability with its HITL evaluation record
// (GDPR Art. 22 posture). Idempotent, so restarts do not re-register.
if (app.Configuration.GetValue("Knowledge:Enabled", false))
{
    using var knowledgeScope = app.Services.CreateScope();
    await KnowledgeAiRegisterBootstrap.RegisterAssistantAsync(knowledgeScope.ServiceProvider);
}

// Configure plugin middleware AFTER building the app
var finalPluginManager = app.Services.GetRequiredService<PluginManager>();
foreach (var plugin in finalPluginManager.LoadedPlugins)
{
    try
    {
        plugin.Configure(app);
    }
    catch (Exception ex)
    {
        var logger = app.Services.GetRequiredService<ILogger<Program>>();
        logger.LogError(ex, "Failed to configure middleware for plugin {ModuleId}", plugin.ModuleId);
    }
}

// Plugin API surface (TDS v2.0 §4.1, R3, milestone M9): contributed
// minimal-API endpoints under /api/{module} plus the JSON Schema endpoint
// for every registered schema provider (R9); the merged OpenAPI document
// is served at GET /openapi/v1.json.
var schemaProviders = app.Services.GetServices<ISchemaProvider>().ToList();
PluginApiMapper.MapPluginApis(app, finalPluginManager.LoadedPlugins, schemaProviders);

// Effective-schema surface (TDS v3.0 sections 4.3 and 4.4, milestone M15):
// the tenant's effective schema and the write-path validator, both behind
// the authorization policy like every other API surface.
app.MapGet(
    "/api/schema-registry/{module}/{entity}/effective",
    (string module, string entity, HttpRequest request, ISchemaRegistryService schemaRegistry, CancellationToken cancellationToken)
        => SchemaRegistryEndpoints.GetEffectiveSchemaAsync(
            schemaRegistry, module, entity, request.Headers["X-Tenant-Id"], cancellationToken))
    .RequireAuthorization();
app.MapPost(
    "/api/schema-registry/{module}/{entity}/validate",
    (string module, string entity, HttpRequest request, ISchemaRegistryService schemaRegistry, CancellationToken cancellationToken)
        => SchemaRegistryEndpoints.ValidateDocumentAsync(
            schemaRegistry, module, entity, request.Headers["X-Tenant-Id"], request.Body, cancellationToken))
    .RequireAuthorization();

// Modeling surface (TDS v3.0 section 6, milestone M16): the UI-facing
// contracts over the primitive families: status transition preview and
// legal targets, taxonomy breadcrumbs, the stale-fields view and
// propagation planning, plus the write/query endpoints for categories,
// relationships, contact mechanisms and contracts. All behind the
// authorization policy like every other API surface.
app.MapPost(
    "/api/modeling/status/{module}/{entity}/preview",
    (string module, string entity, HttpRequest request, IStatusService status, CancellationToken cancellationToken)
        => ModelingEndpoints.PreviewStatusAsync(status, module, entity, request.Body, cancellationToken))
    .RequireAuthorization();
app.MapGet(
    "/api/modeling/status/{module}/{entity}/targets",
    (string module, string entity, string from, IStatusService status, CancellationToken cancellationToken)
        => ModelingEndpoints.GetLegalTargetsAsync(status, module, entity, from, cancellationToken))
    .RequireAuthorization();
app.MapPost(
    "/api/modeling/taxonomy/categories",
    (HttpRequest request, ITaxonomyService taxonomy, CancellationToken cancellationToken)
        => ModelingEndpoints.AddCategoryAsync(taxonomy, request.Body, cancellationToken))
    .RequireAuthorization();
app.MapGet(
    "/api/modeling/taxonomy/categories/{id:guid}/breadcrumb",
    (Guid id, ITaxonomyService taxonomy, CancellationToken cancellationToken)
        => ModelingEndpoints.GetBreadcrumbAsync(taxonomy, id, cancellationToken))
    .RequireAuthorization();
app.MapPost(
    "/api/modeling/ownership/stale-fields",
    (HttpRequest request, IDataOwnershipService ownership, CancellationToken cancellationToken)
        => ModelingEndpoints.FindStaleFieldsAsync(ownership, request.Body, cancellationToken))
    .RequireAuthorization();
app.MapPost(
    "/api/modeling/ownership/propagate",
    (HttpRequest request, IDataOwnershipService ownership, CancellationToken cancellationToken)
        => ModelingEndpoints.PropagateAsync(ownership, request.Body, cancellationToken))
    .RequireAuthorization();
app.MapPost(
    "/api/modeling/relationships",
    (HttpRequest request, IRelationshipService relationships, CancellationToken cancellationToken)
        => ModelingEndpoints.AddRelationshipAsync(relationships, request.Body, cancellationToken))
    .RequireAuthorization();
app.MapGet(
    "/api/modeling/relationships/{partyRef:guid}",
    (Guid partyRef, string? on, IRelationshipService relationships, CancellationToken cancellationToken)
        => ModelingEndpoints.ListEffectiveRelationshipsAsync(relationships, partyRef, on, cancellationToken))
    .RequireAuthorization();
app.MapPost(
    "/api/modeling/contact-mechanisms",
    (HttpRequest request, IContactMechanismService contacts, CancellationToken cancellationToken)
        => ModelingEndpoints.AddContactMechanismAsync(contacts, request.Body, cancellationToken))
    .RequireAuthorization();
app.MapGet(
    "/api/modeling/contact-mechanisms/{partyRef:guid}",
    (Guid partyRef, IContactMechanismService contacts, CancellationToken cancellationToken)
        => ModelingEndpoints.ListContactMechanismsAsync(contacts, partyRef, cancellationToken))
    .RequireAuthorization();
app.MapPost(
    "/api/modeling/contracts",
    (HttpRequest request, IContractService contracts, CancellationToken cancellationToken)
        => ModelingEndpoints.AddContractAsync(contracts, request.Body, cancellationToken))
    .RequireAuthorization();
app.MapGet(
    "/api/modeling/contracts/due-obligations",
    (string? on, IContractService contracts, CancellationToken cancellationToken)
        => ModelingEndpoints.GetDueObligationsAsync(contracts, on, cancellationToken))
    .RequireAuthorization();

// Rules surface (TDS v3.0 section 6.7, milestone M17): tier T2 decision
// tables as versioned registry data: registration, the tenant-aware
// effective-table read, and server-side evaluation with the why-panel
// trace. All behind the authorization policy like every other API
// surface.
app.MapPost(
    "/api/rules/decision-tables",
    (HttpRequest request, IDecisionTableService rules, CancellationToken cancellationToken)
        => RulesEndpoints.RegisterDecisionTableAsync(rules, request.Body, cancellationToken))
    .RequireAuthorization();
app.MapGet(
    "/api/rules/decision-tables/{code}",
    (string code, HttpRequest request, IDecisionTableService rules, CancellationToken cancellationToken)
        => RulesEndpoints.GetEffectiveDecisionTableAsync(rules, code, request.Headers["X-Tenant-Id"], cancellationToken))
    .RequireAuthorization();
app.MapPost(
    "/api/rules/evaluate",
    (HttpRequest request, IDecisionTableService rules, CancellationToken cancellationToken)
        => RulesEndpoints.EvaluateAsync(rules, request.Body, request.Headers["X-Tenant-Id"], cancellationToken))
    .RequireAuthorization();

// Compliance surface (TDS v3.0 section 10, milestone M18): the GDPR
// data map, the erasure drill with legal holds, the retention policy
// table with clock resolution, and the tenant-scoped audit store. All
// behind the authorization policy like every other API surface.
app.MapGet(
    "/api/compliance/data-map",
    (HttpRequest request, IDataMapService dataMap, CancellationToken cancellationToken)
        => ComplianceEndpoints.GenerateDataMapAsync(dataMap, request.Headers["X-Tenant-Id"], cancellationToken))
    .RequireAuthorization();
app.MapPost(
    "/api/compliance/erasure-requests",
    (HttpRequest request, IErasureService erasure, CancellationToken cancellationToken)
        => ComplianceEndpoints.RequestErasureAsync(erasure, request.Body, cancellationToken))
    .RequireAuthorization();
app.MapGet(
    "/api/compliance/erasure-requests/{id:guid}",
    (Guid id, IErasureService erasure, CancellationToken cancellationToken)
        => ComplianceEndpoints.GetErasureRequestAsync(erasure, id, cancellationToken))
    .RequireAuthorization();
app.MapGet(
    "/api/compliance/erasure-requests",
    (string? tenantId, IErasureService erasure, CancellationToken cancellationToken)
        => ComplianceEndpoints.ListErasureRequestsAsync(erasure, tenantId, cancellationToken))
    .RequireAuthorization();
app.MapPost(
    "/api/compliance/legal-holds",
    (HttpRequest request, IErasureService erasure, CancellationToken cancellationToken)
        => ComplianceEndpoints.AddLegalHoldAsync(erasure, request.Body, cancellationToken))
    .RequireAuthorization();
app.MapGet(
    "/api/compliance/legal-holds",
    (string? tenantId, IErasureService erasure, CancellationToken cancellationToken)
        => ComplianceEndpoints.ListLegalHoldsAsync(erasure, tenantId, cancellationToken))
    .RequireAuthorization();
app.MapPost(
    "/api/compliance/retention/policies",
    (HttpRequest request, IRetentionService retention, CancellationToken cancellationToken)
        => ComplianceEndpoints.RegisterRetentionPolicyAsync(retention, request.Body, cancellationToken))
    .RequireAuthorization();
app.MapGet(
    "/api/compliance/retention/policies",
    (IRetentionService retention, CancellationToken cancellationToken)
        => ComplianceEndpoints.ListRetentionPoliciesAsync(retention, cancellationToken))
    .RequireAuthorization();
app.MapPost(
    "/api/compliance/retention/evaluate",
    (HttpRequest request, IRetentionService retention, CancellationToken cancellationToken)
        => ComplianceEndpoints.EvaluateRetentionAsync(retention, request.Body, cancellationToken))
    .RequireAuthorization();
app.MapGet(
    "/api/compliance/audit",
    (string? tenantId, string? module, IAuditService audit, CancellationToken cancellationToken)
        => ComplianceEndpoints.ListAuditAsync(audit, tenantId, module, cancellationToken))
    .RequireAuthorization();

// NIS2/DORA/AI register surface (TDS v3.0 sections 10.2 to 10.4,
// milestone M18 part 3): the incident register with its NIS2 and DORA
// reporting steps, the module risk register with the control
// self-assessments, the ICT services register and the AI register.
app.MapPost(
    "/api/compliance/incidents",
    (HttpRequest request, IIncidentService incidents, CancellationToken cancellationToken)
        => ComplianceEndpoints.RegisterIncidentAsync(incidents, request.Body, cancellationToken))
    .RequireAuthorization();
app.MapGet(
    "/api/compliance/incidents",
    (string? tenantId, IIncidentService incidents, CancellationToken cancellationToken)
        => ComplianceEndpoints.ListIncidentsAsync(incidents, tenantId, cancellationToken))
    .RequireAuthorization();
app.MapGet(
    "/api/compliance/incidents/overdue",
    (string? on, string? tenantId, IIncidentService incidents, CancellationToken cancellationToken)
        => ComplianceEndpoints.ListOverdueAsync(incidents, on, tenantId, cancellationToken))
    .RequireAuthorization();
app.MapPost(
    "/api/compliance/incidents/{incidentId:guid}/nis2-report",
    (Guid incidentId, HttpRequest request, IIncidentService incidents, CancellationToken cancellationToken)
        => ComplianceEndpoints.MarkNis2ReportedAsync(incidents, incidentId, request.Body, cancellationToken))
    .RequireAuthorization();
app.MapPost(
    "/api/compliance/incidents/{incidentId:guid}/dora-report",
    (Guid incidentId, HttpRequest request, IIncidentService incidents, CancellationToken cancellationToken)
        => ComplianceEndpoints.MarkDoraReportedAsync(incidents, incidentId, request.Body, cancellationToken))
    .RequireAuthorization();
app.MapPost(
    "/api/compliance/risk-entries",
    (HttpRequest request, IRiskRegisterService risks, CancellationToken cancellationToken)
        => ComplianceEndpoints.AddRiskEntryAsync(risks, request.Body, cancellationToken))
    .RequireAuthorization();
app.MapGet(
    "/api/compliance/risk-entries",
    (string? tenantId, IRiskRegisterService risks, CancellationToken cancellationToken)
        => ComplianceEndpoints.ListRiskEntriesAsync(risks, tenantId, cancellationToken))
    .RequireAuthorization();
app.MapPost(
    "/api/compliance/control-assessments",
    (HttpRequest request, IRiskRegisterService risks, CancellationToken cancellationToken)
        => ComplianceEndpoints.AddControlAssessmentAsync(risks, request.Body, cancellationToken))
    .RequireAuthorization();
app.MapGet(
    "/api/compliance/control-assessments",
    (string? tenantId, IRiskRegisterService risks, CancellationToken cancellationToken)
        => ComplianceEndpoints.ListControlAssessmentsAsync(risks, tenantId, cancellationToken))
    .RequireAuthorization();
app.MapPost(
    "/api/compliance/ict-services",
    (HttpRequest request, IIctRegisterService ict, CancellationToken cancellationToken)
        => ComplianceEndpoints.AddIctServiceAsync(ict, request.Body, cancellationToken))
    .RequireAuthorization();
app.MapGet(
    "/api/compliance/ict-services",
    (string? tenantId, IIctRegisterService ict, CancellationToken cancellationToken)
        => ComplianceEndpoints.ListIctServicesAsync(ict, tenantId, cancellationToken))
    .RequireAuthorization();
app.MapPost(
    "/api/compliance/ai-register",
    (HttpRequest request, IAiRegisterService ai, CancellationToken cancellationToken)
        => ComplianceEndpoints.RegisterAiCapabilityAsync(ai, request.Body, cancellationToken))
    .RequireAuthorization();
app.MapGet(
    "/api/compliance/ai-register",
    (string? tenantId, IAiRegisterService ai, CancellationToken cancellationToken)
        => ComplianceEndpoints.ListAiCapabilitiesAsync(ai, tenantId, cancellationToken))
    .RequireAuthorization();

// Compliance pack export (TDS v3.0 section 10.5, milestone M18 part
// 4): one JSON file download bundling the data map, retention rules,
// legal holds, erasure evidence, the NIS2/DORA registers, the AI
// register and the audit summary.
app.MapGet(
    "/api/compliance/pack",
    (string? tenantId, ICompliancePackService packs, CancellationToken cancellationToken)
        => ComplianceEndpoints.ExportPackAsync(packs, tenantId, cancellationToken))
    .RequireAuthorization();

// DORA deep pack surface (TDS v3.0 section 10.3, milestone M20 part
// 3): the resilience-testing records and the DORA register export.
app.MapPost(
    "/api/compliance/resilience-tests",
    (HttpRequest request, IResilienceTestService resilience, CancellationToken cancellationToken)
        => ComplianceEndpoints.RecordResilienceTestAsync(resilience, request.Body, cancellationToken))
    .RequireAuthorization();
app.MapGet(
    "/api/compliance/resilience-tests",
    (string? tenantId, IResilienceTestService resilience, CancellationToken cancellationToken)
        => ComplianceEndpoints.ListResilienceTestsAsync(resilience, tenantId, cancellationToken))
    .RequireAuthorization();
app.MapGet(
    "/api/compliance/dora-register",
    (string? tenantId, IDoraRegisterService dora, CancellationToken cancellationToken)
        => ComplianceEndpoints.ExportDoraRegisterAsync(dora, tenantId, cancellationToken))
    .RequireAuthorization();

// Approval human task surface (TDS v3.0 section 6.7, milestone M17): the
// endpoints sit on the SharedKernel IApprovalFlow seam: request a
// decision, read a ticket, list pending tickets, record the decision.
// Only while Workflows:Enabled is on, because the flow implementation is
// Elsa-backed; behind the authorization policy like every other API
// surface.
if (app.Configuration.GetValue("Workflows:Enabled", false))
{
    app.MapPost(
        "/api/workflows/approvals",
        (HttpRequest request, IApprovalFlow approvals, CancellationToken cancellationToken)
            => ApprovalEndpoints.RequestApprovalAsync(approvals, request.Body, cancellationToken))
        .RequireAuthorization();
    app.MapGet(
        "/api/workflows/approvals/pending",
        (string? tenantId, IApprovalFlow approvals, CancellationToken cancellationToken)
            => ApprovalEndpoints.ListPendingApprovalsAsync(approvals, tenantId, cancellationToken))
        .RequireAuthorization();
    app.MapGet(
        "/api/workflows/approvals/{ticketId:guid}",
        (Guid ticketId, IApprovalFlow approvals, CancellationToken cancellationToken)
            => ApprovalEndpoints.GetApprovalAsync(approvals, ticketId, cancellationToken))
        .RequireAuthorization();
    app.MapPost(
        "/api/workflows/approvals/{ticketId:guid}/decision",
        (Guid ticketId, HttpRequest request, IApprovalFlow approvals, CancellationToken cancellationToken)
            => ApprovalEndpoints.DecideApprovalAsync(approvals, ticketId, request.Body, cancellationToken))
        .RequireAuthorization();
}

// Obligation monitoring human task surface (TDS v3.0 section 6.7,
// milestone M17): the endpoints sit on the SharedKernel IObligationFlow
// seam: start a watch on a due obligation, read one watch, list
// watching entries, record the fulfillment confirmation. Only while
// Workflows:Enabled is on, because the flow implementation is
// Elsa-backed; behind the authorization policy like every other API
// surface.
if (app.Configuration.GetValue("Workflows:Enabled", false))
{
    app.MapPost(
        "/api/workflows/obligations",
        (HttpRequest request, IObligationFlow obligations, CancellationToken cancellationToken)
            => ObligationEndpoints.WatchObligationAsync(obligations, request.Body, cancellationToken))
        .RequireAuthorization();
    app.MapGet(
        "/api/workflows/obligations/watching",
        (string? tenantId, IObligationFlow obligations, CancellationToken cancellationToken)
            => ObligationEndpoints.ListWatchingAsync(obligations, tenantId, cancellationToken))
        .RequireAuthorization();
    app.MapGet(
        "/api/workflows/obligations/{obligationId:guid}",
        (Guid obligationId, IObligationFlow obligations, CancellationToken cancellationToken)
            => ObligationEndpoints.GetWatchAsync(obligations, obligationId, cancellationToken))
        .RequireAuthorization();
    app.MapPost(
        "/api/workflows/obligations/{obligationId:guid}/fulfillment",
        (Guid obligationId, HttpRequest request, IObligationFlow obligations, CancellationToken cancellationToken)
            => ObligationEndpoints.FulfillObligationAsync(obligations, obligationId, request.Body, cancellationToken))
        .RequireAuthorization();
}

// AI tool surface (TDS v3.0 sections 9.1 to 9.3, milestone M24 part
// 4): the per-module MCP-style tool catalogue and the invoke endpoint
// behind the caller's per-plugin policies. Only while the knowledge
// surface is enabled (org decision #111) and the Elsa runtime is up,
// because every tool dispatches through its workflow; behind the
// authorization policy like every other API surface.
if (app.Configuration.GetValue("Knowledge:Enabled", false)
    && app.Configuration.GetValue("Workflows:Enabled", false))
{
    app.MapGet(
        "/api/ai/tools",
        (ClaimsPrincipal user, AiToolPermissionService permissions, CancellationToken cancellationToken)
            => AiToolEndpoints.ListToolsAsync(user, permissions, cancellationToken))
        .RequireAuthorization();
    app.MapPost(
        "/api/ai/tools/{toolName}/invoke",
        (string toolName, ClaimsPrincipal user, HttpRequest request, AiToolExecutionService execution, CancellationToken cancellationToken)
            => AiToolEndpoints.InvokeToolAsync(toolName, user, request, execution, cancellationToken))
        .RequireAuthorization();
}

// Serve the merged OpenAPI document (the Swagger UI is development-only;
// the JSON document carries no secrets and the endpoints stay secured by
// the per-plugin policies).
app.UseSwagger();
if (app.Environment.IsDevelopment())
{
    app.UseSwaggerUI();
}

// Configure the HTTP request pipeline.
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
    app.UseHsts();
}

app.UseHttpsRedirection();

// Add authentication and authorization middleware
app.UseAuthentication();
app.UseAuthorization();

app.UseStaticFiles();
app.UseAntiforgery();
app.Use(async (context, next) =>
{
    const string correlationIdHeader = "X-Correlation-ID";
    var correlationId = context.Request.Headers[correlationIdHeader].FirstOrDefault();
    if (string.IsNullOrWhiteSpace(correlationId))
    {
        correlationId = Guid.NewGuid().ToString("N");
    }

    context.Response.Headers[correlationIdHeader] = correlationId;
    context.TraceIdentifier = correlationId;

    // Store correlation ID in items for plugin access
    context.Items["CorrelationId"] = correlationId;

    await next();
});

// Health probe metrics (TDS v2.0 §4.10, milestone M13): every /health* call
// is recorded into the OTel health counters/histogram (no-op when telemetry
// is disabled), so dashboards and alerts see kubelet probe failures too.
app.Use(async (context, next) =>
{
    if (!context.Request.Path.StartsWithSegments("/health"))
    {
        await next();
        return;
    }

    var probeStopwatch = System.Diagnostics.Stopwatch.StartNew();
    await next();
    var healthMetrics = context.RequestServices.GetService<HealthMetricsService>();
    healthMetrics?.RecordHealthCheck(
        context.Request.Path.Value ?? "/health",
        context.Response.StatusCode == StatusCodes.Status200OK ? HealthStatus.Healthy : HealthStatus.Unhealthy,
        probeStopwatch.Elapsed.TotalMilliseconds);
});

// Health probe mapping (TDS v2.0 §4.11, R12, milestone M13): /health/live is
// DB-free, /health/ready gates on the "ready"-tagged checks, and /health keeps
// the aggregate view. Anonymous probe access is OPT-IN default-off (org G4
// pattern, PluginJobRunner #18 fix v1.0.5): without the opt-in the endpoints
// require authentication; the Kubernetes Deployment (deploy/helm/erplight)
// sets ERPLIGHT_ALLOW_ANONYMOUS_HEALTH_PROBES so kubelet probes work.
var allowAnonymousHealthProbes =
    IsTruthy(Environment.GetEnvironmentVariable("ERPLIGHT_ALLOW_ANONYMOUS_HEALTH_PROBES"))
    || builder.Configuration.GetValue<bool>("Health:AllowAnonymousProbes");

void MapClusterHealthEndpoint(string pattern, Func<HealthCheckRegistration, bool>? predicate)
{
    var endpoint = app.MapHealthChecks(pattern, new HealthCheckOptions
    {
        Predicate = predicate,
        ResultStatusCodes =
        {
            [HealthStatus.Healthy] = StatusCodes.Status200OK,
            [HealthStatus.Degraded] = StatusCodes.Status200OK,
            [HealthStatus.Unhealthy] = StatusCodes.Status503ServiceUnavailable
        }
    });
    if (!allowAnonymousHealthProbes)
    {
        endpoint.RequireAuthorization();
    }
}

MapClusterHealthEndpoint("/health/live", _ => false);
MapClusterHealthEndpoint("/health/ready", check => check.Tags.Contains("ready"));
MapClusterHealthEndpoint("/health", null);

// G4 helper: the anonymous probe exemption is explicit opt-in ("true"/"1"),
// never a default.
// PRT-2 (#53): wrap every outbound external call in per-attempt timeout +
// retry (exponential backoff + jitter) + circuit breaker. One breaker per
// backend, so one broken dependency does not trip the others. The bootstrap
// OpenBao login above deliberately stays fail-fast (no handler attached).
IHttpClientBuilder AddExternalCallResilience(IHttpClientBuilder clientBuilder, string backend)
    => clientBuilder.AddHttpMessageHandler(sp => new ResilienceHandler(
        ResiliencePolicies.CreateExternalCallPolicy(backend, logger: sp.GetRequiredService<ILogger<ResilienceHandler>>())));

static bool IsTruthy(string? value) =>
    value is not null &&
    (value.Equals("true", StringComparison.OrdinalIgnoreCase) || value.Trim().Equals("1"));

app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

// Handle graceful shutdown of plugins
app.Lifetime.ApplicationStopping.Register(async () =>
{
    var shutdownPluginManager = app.Services.GetRequiredService<PluginManager>();
    await shutdownPluginManager.ShutdownAsync();
});

app.Run();

public partial class Program { }
