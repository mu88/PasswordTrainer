using System.Diagnostics.CodeAnalysis;
using PasswordTrainer;

namespace PasswordTrainer;

internal enum CliCommand
{
    InitializeSecrets,
    AddPassword,
}

[ExcludeFromCodeCoverage(Justification = "CLI host bootstrap — commands are covered by unit tests")]
internal static class CliBootstrap
{
    internal static async Task<int> RunAsync(string[] args, CliCommand command)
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
                .AddSingleton<AddPasswordCommand>()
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
                return command switch
                {
                    CliCommand.InitializeSecrets => await host.Services.GetRequiredService<InitializeSecretsCommand>().ExecuteAsync(stoppingToken),
                    CliCommand.AddPassword => await host.Services.GetRequiredService<AddPasswordCommand>().ExecuteAsync(stoppingToken),
                    _ => throw new ArgumentOutOfRangeException(nameof(command)),
                };
            }
            finally
            {
                await host.StopAsync();
            }
        }
        catch (OperationCanceledException)
        {
            console.WriteLine("Command cancelled. Files may already have been changed.");
            return 1;
        }
        catch (Exception)
        {
            console.WriteLine("Command failed. Files may already have been changed.");
            return 1;
        }
    }
}
