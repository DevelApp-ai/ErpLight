using ERP.Host.Data;
using ERP.Host.Services.Compliance;
using ERP.Host.Services.Knowledge;

namespace ERP.Host.Tests.Services;

/// <summary>
/// M24 part 4 tests (TDS v3.0 section 10.4): the AI register bootstrap
/// of the knowledge assistant. The capability registers once as a
/// transparency-tier capability with its HITL evaluation record; a
/// capability already on the register is left alone, so restarts do
/// not trip the duplicate guard.
/// </summary>
public class KnowledgeAiRegisterBootstrapTests
{
    private sealed class FakeAiRegisterService : IAiRegisterService
    {
        public List<AiRegisterRow> Rows { get; } = new();

        public List<string> RegisteredCapabilities { get; } = new();

        public Task<AiRegisterRow> RegisterCapabilityAsync(
            string capability,
            string tier,
            string? transparencyArtifactRef,
            string? evaluationRecordJson,
            Guid? tenantId,
            CancellationToken cancellationToken = default)
        {
            RegisteredCapabilities.Add(capability);
            var row = new AiRegisterRow
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                Capability = capability,
                Tier = tier,
                TransparencyArtifactRef = transparencyArtifactRef,
                EvaluationRecordJson = evaluationRecordJson,
                CreatedAtUtc = DateTime.UtcNow
            };
            Rows.Add(row);
            return Task.FromResult(row);
        }

        public Task<IReadOnlyList<AiRegisterRow>> ListAsync(Guid? tenantId, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<AiRegisterRow>>(Rows);
    }

    private static IServiceProvider Provider(FakeAiRegisterService register)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IAiRegisterService>(register);
        return services.BuildServiceProvider();
    }

    [Fact]
    public async Task RegisterAssistantAsync_RegistersTheTransparencyCapability()
    {
        // Arrange
        var register = new FakeAiRegisterService();

        // Act
        await KnowledgeAiRegisterBootstrap.RegisterAssistantAsync(Provider(register));

        // Assert: the capability registers exactly once, as
        // transparency tier, with the HITL evaluation record and the
        // transparency artifact reference.
        var capability = Assert.Single(register.Rows);
        Assert.Equal(KnowledgeAiRegisterBootstrap.Capability, capability.Capability);
        Assert.Equal("transparency", capability.Tier);
        Assert.Equal("docs/M24-Knowledge-Activation.md", capability.TransparencyArtifactRef);
        Assert.Contains("decision support", capability.EvaluationRecordJson);
        Assert.Contains("Art. 22", capability.EvaluationRecordJson);
        Assert.Contains("fail-closed", capability.EvaluationRecordJson);
    }

    [Fact]
    public async Task RegisterAssistantAsync_AlreadyRegistered_IsIdempotent()
    {
        // Arrange: the capability is already on the register.
        var register = new FakeAiRegisterService();
        await KnowledgeAiRegisterBootstrap.RegisterAssistantAsync(Provider(register));

        // Act: a restart runs the bootstrap again.
        await KnowledgeAiRegisterBootstrap.RegisterAssistantAsync(Provider(register));

        // Assert: no duplicate registration.
        var capability = Assert.Single(register.Rows);
        Assert.Equal(KnowledgeAiRegisterBootstrap.Capability, capability.Capability);
    }
}
