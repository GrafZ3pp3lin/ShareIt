using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using IPNetwork = System.Net.IPNetwork;

namespace kroet.ShareIt.Api.Configuration;

/// <summary>
/// Fails closed on incomplete or unsafe production configuration. Development
/// and Testing keep their permissive local defaults; auth, host and proxy
/// settings in Production are security policy, not optional knobs.
/// </summary>
public static class ProductionConfigurationValidator
{
    /// <summary>
    /// Validates the configuration for the given environment. Does nothing
    /// outside Production.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// One or more production settings are missing or unsafe.
    /// </exception>
    public static void Validate(IConfiguration configuration, IHostEnvironment environment)
    {
        if (!environment.IsProduction())
        {
            return;
        }

        var errors = new List<string>();

        if (string.IsNullOrWhiteSpace(configuration["Auth:Authority"]))
        {
            errors.Add("Auth:Authority is required.");
        }

        if (string.IsNullOrWhiteSpace(configuration["Auth:Audience"]))
        {
            errors.Add("Auth:Audience is required.");
        }

        if (!configuration.GetValue("Auth:RequireHttpsMetadata", true))
        {
            errors.Add("Auth:RequireHttpsMetadata must be true.");
        }

        if (!configuration.GetValue("Auth:Dpop:Required", true))
        {
            errors.Add("Auth:Dpop:Required must be true.");
        }

        ValidateAllowedHosts(configuration, errors);
        ValidateCorsOrigins(configuration, errors);
        ValidateForwardedHeaders(configuration, errors);

        if (errors.Count > 0)
        {
            throw new InvalidOperationException(
                "Refusing to start with unsafe production configuration: " + string.Join(" ", errors));
        }
    }

    private static void ValidateAllowedHosts(IConfiguration configuration, List<string> errors)
    {
        var hosts = SplitList(configuration["AllowedHosts"]);

        if (hosts.Length == 0)
        {
            errors.Add("AllowedHosts must contain at least one host.");
            return;
        }

        if (hosts.Any(host => host.Contains('*', StringComparison.Ordinal)))
        {
            errors.Add("AllowedHosts must not contain wildcards.");
        }
    }

    private static void ValidateCorsOrigins(IConfiguration configuration, List<string> errors)
    {
        var origins = configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];

        if (origins.Any(origin => origin?.Contains('*', StringComparison.Ordinal) == true))
        {
            errors.Add("Cors:AllowedOrigins must not contain wildcards.");
        }
    }

    private static void ValidateForwardedHeaders(IConfiguration configuration, List<string> errors)
    {
        if (configuration.GetValue("ForwardedHeaders:TrustAll", false))
        {
            errors.Add("ForwardedHeaders:TrustAll must be false.");
        }

        var networks = configuration.GetSection(ForwardedHeadersSettings.SectionName + ":KnownNetworks")
            .Get<string[]>() ?? [];
        var configured = SplitList(networks);
        if (configured.Length == 0)
        {
            errors.Add("ForwardedHeaders:KnownNetworks must contain at least one trusted CIDR range.");
            return;
        }

        foreach (var network in configured)
        {
            if (!IPNetwork.TryParse(network, out var parsed))
            {
                errors.Add($"ForwardedHeaders:KnownNetworks contains an invalid CIDR range: '{network}'.");
            }
            else if (parsed.PrefixLength == 0)
            {
                errors.Add("ForwardedHeaders:KnownNetworks must not trust every address (a /0 range).");
            }
        }
    }

    private static string[] SplitList(string? value)
        => string.IsNullOrWhiteSpace(value)
            ? []
            : value.Split([';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static string[] SplitList(string[]? values)
        => values is null
            ? []
            : values
                .SelectMany(value => SplitList(value))
                .Where(value => value.Length > 0)
                .ToArray();
}
