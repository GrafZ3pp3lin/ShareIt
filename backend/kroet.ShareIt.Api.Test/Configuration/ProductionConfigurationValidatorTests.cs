using kroet.ShareIt.Api.Configuration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using NSubstitute;

namespace kroet.ShareIt.Api.Test.Configuration;

/// <summary>
/// Production must fail closed on incomplete auth, wildcard hosts/origins and
/// an untrusted forwarded-header setup. Development keeps the existing
/// permissive local defaults.
/// </summary>
[TestClass]
public sealed class ProductionConfigurationValidatorTests
{
    private static IHostEnvironment Environment(string name)
    {
        var environment = Substitute.For<IHostEnvironment>();
        environment.EnvironmentName.Returns(name);
        return environment;
    }

    private static IConfiguration Configuration(Dictionary<string, string?> values)
        => new ConfigurationBuilder().AddInMemoryCollection(values).Build();

    private static Dictionary<string, string?> ValidProduction() => new()
    {
        ["Auth:Authority"] = "https://auth.example.test/realms/shareit",
        ["Auth:Audience"] = "shareit-api",
        ["Auth:RequireHttpsMetadata"] = "true",
        ["Auth:Dpop:Required"] = "true",
        ["AllowedHosts"] = "api.example.test",
        ["Cors:AllowedOrigins:0"] = "https://app.example.test",
        ["ForwardedHeaders:TrustAll"] = "false",
        ["ForwardedHeaders:KnownNetworks:0"] = "172.18.0.0/16"
    };

    [TestMethod]
    public void Validate_WithSafeProductionConfiguration_Passes()
    {
        ProductionConfigurationValidator.Validate(Configuration(ValidProduction()), Environment("Production"));
    }

    [TestMethod]
    public void Validate_InDevelopment_IgnoresUnsafeLocalDefaults()
    {
        var values = new Dictionary<string, string?>
        {
            ["AllowedHosts"] = "*",
            ["ForwardedHeaders:TrustAll"] = "true"
        };

        ProductionConfigurationValidator.Validate(Configuration(values), Environment("Development"));
    }

    [TestMethod]
    [DataRow("Auth:Authority")]
    [DataRow("Auth:Audience")]
    public void Validate_WhenRequiredAuthSettingIsMissing_Throws(string key)
    {
        var values = ValidProduction();
        values[key] = "";

        Assert.ThrowsExactly<InvalidOperationException>(
            () => ProductionConfigurationValidator.Validate(Configuration(values), Environment("Production")));
    }

    [TestMethod]
    [DataRow("Auth:RequireHttpsMetadata")]
    [DataRow("Auth:Dpop:Required")]
    public void Validate_WhenSecurityPolicyIsDisabled_Throws(string key)
    {
        var values = ValidProduction();
        values[key] = "false";

        Assert.ThrowsExactly<InvalidOperationException>(
            () => ProductionConfigurationValidator.Validate(Configuration(values), Environment("Production")));
    }

    [TestMethod]
    [DataRow("", "https://app.example.test")]
    [DataRow("*", "https://app.example.test")]
    [DataRow("api.example.test", "https://*.example.test")]
    public void Validate_WhenHostOrOriginUsesAWildcard_Throws(
        string allowedHosts,
        string origin)
    {
        var values = ValidProduction();
        values["AllowedHosts"] = allowedHosts;
        values["Cors:AllowedOrigins:0"] = origin;

        Assert.ThrowsExactly<InvalidOperationException>(
            () => ProductionConfigurationValidator.Validate(Configuration(values), Environment("Production")));
    }

    [TestMethod]
    public void Validate_WhenProxyIsTrustedIndiscriminately_Throws()
    {
        var values = ValidProduction();
        values["ForwardedHeaders:TrustAll"] = "true";

        Assert.ThrowsExactly<InvalidOperationException>(
            () => ProductionConfigurationValidator.Validate(Configuration(values), Environment("Production")));
    }

    [TestMethod]
    public void Validate_WhenNoTrustedNetworkIsConfigured_Throws()
    {
        var values = ValidProduction();
        values.Remove("ForwardedHeaders:KnownNetworks:0");

        Assert.ThrowsExactly<InvalidOperationException>(
            () => ProductionConfigurationValidator.Validate(Configuration(values), Environment("Production")));
    }

    [TestMethod]
    [DataRow("not-a-cidr")]
    [DataRow("172.18.0.0/33")]
    [DataRow("0.0.0.0/0")]
    public void Validate_WhenTrustedNetworkIsInvalidOrTooBroad_Throws(string network)
    {
        var values = ValidProduction();
        values["ForwardedHeaders:KnownNetworks:0"] = network;

        Assert.ThrowsExactly<InvalidOperationException>(
            () => ProductionConfigurationValidator.Validate(Configuration(values), Environment("Production")));
    }
}
