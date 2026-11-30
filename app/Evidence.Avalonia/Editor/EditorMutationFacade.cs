using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using Avalonia.Controls;
using CodeWF.Avalonia.Markdown.Editor.Controls;
using CodeWF.Avalonia.Markdown.Editor.Controls.Wysiwyg;
using CodeWF.Avalonia.Markdown.Editor.Services;

namespace Evidence.Editor;

internal sealed class EditorMutationFacade
{
        public const string ExpectedEngineVersion = "12.2.48";

    private static readonly FieldInfo? ModelsField =
        typeof(MarkdownLiveEditorView).GetField("_models", BindingFlags.Instance | BindingFlags.NonPublic);

    private static readonly MethodInfo? RebuildBlocksMethod =
        typeof(MarkdownLiveEditorView).GetMethod("RebuildBlocks", BindingFlags.Instance | BindingFlags.NonPublic);

    private static readonly MethodInfo? RaiseChangedMethod =
        typeof(MarkdownLiveEditorView).GetMethod("RaiseChanged", BindingFlags.Instance | BindingFlags.NonPublic);

    
    
    private static readonly ConcurrentDictionary<Type, PropertyInfo?> TableModelProperties = new();

    public static EditorMutationFacade Instance { get; } = new();

        public string DetectedEngineVersion { get; }

        public bool IsAvailable { get; }

    private EditorMutationFacade()
    {
        DetectedEngineVersion = ReadEngineVersion();
        IsAvailable = ModelsField is not null && RebuildBlocksMethod is not null &&
                      RaiseChangedMethod is not null && DetectedEngineVersion == ExpectedEngineVersion;
        if (!IsAvailable)
        {
            Trace.TraceError(
                $"Несовместимая версия CodeWF.Avalonia.Markdown: {DetectedEngineVersion}; " +
                $"ожидается {ExpectedEngineVersion}. Структурные действия редактора отключены.");
        }
    }

        public bool TryGetModels(MarkdownLiveEditorView editor, out List<MarkdownBlockModel> models)
    {
        if (IsAvailable && ModelsField?.GetValue(editor) is List<MarkdownBlockModel> found)
        {
            models = found;
            return true;
        }
        models = [];
        return false;
    }

        public object? GetTableModel(Control view)
    {
        if (!IsAvailable)
            return null;
        var property = TableModelProperties.GetOrAdd(view.GetType(), type =>
            type.GetProperty("Model", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic));
        return property?.GetValue(view);
    }

        public bool Mutate(MarkdownLiveEditorView editor, Action<List<MarkdownBlockModel>> mutate,
        Action<Action> runWithoutEditorEvent)
    {
        if (!IsAvailable || ModelsField?.GetValue(editor) is not List<MarkdownBlockModel> models ||
            RebuildBlocksMethod is null || RaiseChangedMethod is null)
            return false;
        mutate(models);
        RebuildBlocksMethod.Invoke(editor, null);
        runWithoutEditorEvent(() => RaiseChangedMethod.Invoke(editor, null));
        return true;
    }

    private static string ReadEngineVersion()
    {
        var assembly = typeof(MarkdownLiveEditorView).Assembly;
        var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion;
        var text = string.IsNullOrWhiteSpace(informational)
            ? assembly.GetName().Version?.ToString() ?? "unknown"
            : informational;
        var suffix = text.IndexOf('+');
        if (suffix >= 0)
            text = text[..suffix];
        text = text.Trim();
        
        return text.EndsWith(".0", StringComparison.Ordinal) ? text[..^2] : text;
    }
}
