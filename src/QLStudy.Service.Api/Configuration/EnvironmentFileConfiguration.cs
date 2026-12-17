using System.Text;

namespace QLStudy.Service.Api.Configuration;

public static class EnvironmentFileConfiguration
{
    public static void AddEnvironmentFiles(this WebApplicationBuilder builder, string[] args)
    {
        var contentRoot = builder.Environment.ContentRootPath;
        var repositoryRoot = Path.GetFullPath(Path.Combine(contentRoot, "..", ".."));
        var environmentRoot = File.Exists(Path.Combine(repositoryRoot, "QLStudy.API.slnx"))
            ? repositoryRoot
            : contentRoot;

        string[] files = [".env", $".env.{builder.Environment.EnvironmentName}"];
        foreach (var fileName in files)
        {
            var path = Path.Combine(environmentRoot, fileName);
            if (!File.Exists(path))
            {
                continue;
            }

            var values = ParseDotEnvFile(path, fileName);
            builder.Configuration.AddInMemoryCollection(values);
        }

        // OS environment variables and CLI arguments always take precedence over dotenv files.
        builder.Configuration.AddEnvironmentVariables();
        builder.Configuration.AddCommandLine(args);
    }

    public static void ValidateRequiredSecrets(this IConfiguration configuration, string databaseProvider)
    {
        var secretKey = configuration["Jwt:SecretKey"];
        if (string.IsNullOrWhiteSpace(secretKey) || Encoding.UTF8.GetByteCount(secretKey) < 32)
        {
            throw new InvalidOperationException(
                "Configuration 'Jwt:SecretKey' is missing or shorter than 32 UTF-8 bytes. Configure it via .env or environment variables.");
        }

        var connectionName = databaseProvider.Equals("PostgreSQL", StringComparison.OrdinalIgnoreCase)
            ? "PostgresConnection"
            : "SqliteConnection";

        var connectionString = configuration.GetConnectionString(connectionName);
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException(
                $"Connection string '{connectionName}' is missing for provider '{databaseProvider}'.");
        }
    }

    private static Dictionary<string, string?> ParseDotEnvFile(string filePath, string displayName)
    {
        var result = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);

        try
        {
            foreach (var rawLine in File.ReadLines(filePath, Encoding.UTF8))
            {
                var line = rawLine.Trim();
                if (line.Length == 0 || line.StartsWith('#'))
                {
                    continue;
                }

                if (line.StartsWith("export ", StringComparison.Ordinal))
                {
                    line = line["export ".Length..].TrimStart();
                }

                var separatorIndex = line.IndexOf('=');
                if (separatorIndex <= 0)
                {
                    continue;
                }

                var rawKey = line[..separatorIndex].Trim();
                var rawValue = line[(separatorIndex + 1)..].Trim();
                var normalizedKey = rawKey.Replace("__", ":", StringComparison.Ordinal);
                result[normalizedKey] = UnquoteValue(rawValue);
            }
        }
        catch (IOException)
        {
            throw new InvalidOperationException($"Unable to read environment file '{displayName}'.");
        }

        return result;
    }

    private static string UnquoteValue(string value)
    {
        if (value.Length >= 2)
        {
            var first = value[0];
            var last = value[^1];
            if ((first == '\'' && last == '\'') || (first == '"' && last == '"'))
            {
                return value[1..^1];
            }
        }

        return value;
    }
}
