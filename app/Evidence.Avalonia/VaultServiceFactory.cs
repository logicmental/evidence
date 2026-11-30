using System;
using Microsoft.Extensions.DependencyInjection;

namespace Evidence;

internal sealed class VaultServiceFactory
{
    private readonly IServiceProvider _services;

    public VaultServiceFactory(IServiceProvider services) => _services = services;

    public VaultService Create(string root)
    {
        var context = new VaultContext(root);
        var metadata = ActivatorUtilities.CreateInstance<VaultMetadataService>(_services, context);
        var protection = ActivatorUtilities.CreateInstance<FolderProtectionService>(_services, context);
        var templates = ActivatorUtilities.CreateInstance<VaultTemplateService>(_services, context);
        var files = ActivatorUtilities.CreateInstance<VaultFileService>(_services, context, metadata);
        var search = ActivatorUtilities.CreateInstance<VaultSearchService>(_services, files, metadata);
        return ActivatorUtilities.CreateInstance<VaultService>(_services, context, metadata, protection,
            templates, files, search);
    }
}
