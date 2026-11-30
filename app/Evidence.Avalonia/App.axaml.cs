using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Platform;
using CodeWF.Avalonia.Markdown.Highlighting;
using Microsoft.Extensions.DependencyInjection;
using SukiUI;
using System;
using System.Linq;

namespace Evidence;

public partial class App : Application
{
    internal static IServiceProvider Services { get; private set; } = null!;
    private ServiceProvider? _serviceProvider;

    public SukiTheme Theme { get; private set; } = null!;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        Theme = Styles.OfType<SukiTheme>().Single();
        
        
        CodeWFMarkdownHighlightingExtensions.UseHighlighting(
            "csharp", "python", "javascript", "typescript", "bash", "json", "xml", "css", "sql");
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.ShutdownMode = ShutdownMode.OnMainWindowClose;
            var services = new ServiceCollection();
            services.AddSingleton<PasswordKdfService>();
            services.AddSingleton<EncryptionService>();
            services.AddSingleton<IMarkdownService, MarkdownService>();
            services.AddSingleton<ExportService>();
            services.AddSingleton<VaultServiceFactory>();
            services.AddTransient(provider => new MainWindow(
                provider.GetRequiredService<VaultServiceFactory>(),
                provider.GetRequiredService<EncryptionService>(),
                provider.GetRequiredService<IMarkdownService>(),
                provider.GetRequiredService<ExportService>()));
            _serviceProvider = services.BuildServiceProvider(validateScopes: true);
            Services = _serviceProvider;
            var mainWindow = _serviceProvider.GetRequiredService<MainWindow>();
            using var iconStream = AssetLoader.Open(new Uri("avares://evidence/Assets/evidence.ico"));
            mainWindow.Icon = new WindowIcon(iconStream);
            desktop.MainWindow = mainWindow;
            desktop.Exit += (_, _) =>
            {
                _serviceProvider?.Dispose();
                Services = null!;
            };
        }

        base.OnFrameworkInitializationCompleted();
    }
}