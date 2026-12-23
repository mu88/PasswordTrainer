using System.Diagnostics.CodeAnalysis;
using PasswordTrainer;

namespace PasswordTrainer;

[ExcludeFromCodeCoverage(Justification = "CLI host bootstrap — InitializeSecretsCommand is fully covered by unit tests")]
internal static class CliBootstrap
{
    internal static async Task<int> RunAsync(string[] args)
    {
        var console = new SystemConsole();
        try
        {
            var cliAppBuilder = Host.CreateApplicationBuilder(args);

            cliAppBuilder.Services
                .AddSingleton<IConsole>(console)
                .AddSingleton<IFile, SystemFile>()
                .AddSingleton<ISecretsEncryption, AesGcmSecretsEncryption>()
                .AddSingleton<InitializeSecretsCommand>()
                .AddOptions<PasswordTrainerOptions>()
                .Bind(cliAppBuilder.Configuration.GetSection(PasswordTrainerOptions.SectionName))
                .Validate(opts => Directory.Exists(opts.DataPath), "DataPath must exist")
                .Validate(opts => Directory.Exists(opts.SecretsPath), "SecretsPath must exist")
                .ValidateDataAnnotations()
                .ValidateOnStart();
            cliAppBuilder.Logging.AddFilter("Microsoft.Hosting.Lifetime", LogLevel.Warning);

            using var host = cliAppBuilder.Build();
            await host.StartAsync();
            try
            {
                var stoppingToken = host.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping;
                return await host.Services.GetRequiredService<InitializeSecretsCommand>().ExecuteAsync(stoppingToken);
            }
            finally
            {
                await host.StopAsync();
            }
        }
        catch (OperationCanceledException)
        {
            console.WriteLine("Initialization cancelled. Files may already have been changed.");
            return 1;
        }
        catch (Exception)
        {
            console.WriteLine("Initialization failed. Files may already have been changed.");
            return 1;
        }
    }
}
