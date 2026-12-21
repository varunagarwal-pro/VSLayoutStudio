using VSLayoutStudio.Core.Models;
using VSLayoutStudio.Core.Operations;

namespace VSLayoutStudio.UI.ViewModels;

public sealed class SelectableCatalogItem : ObservableObject
{
    private bool _isSelected;

    public SelectableCatalogItem(CatalogPackage package, bool isSelected)
    {
        Package = package;
        _isSelected = isSelected;
    }

    public CatalogPackage Package { get; }
    public string Id => Package.Id;
    public string DisplayName => Package.DisplayName;
    public string Category => Package.Category;
    public string TypeBadge => Package.IsWorkload ? "Workload" : Package.IsComponentGroup ? "Group" : "Component";
    public string StatusBadge => Package.OutOfSupport ? "Out of Support" : "Active";
    public bool OutOfSupport => Package.OutOfSupport;

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }
}

public sealed class SelectableOrphanItem : ObservableObject
{
    private bool _isSelected = true;

    public SelectableOrphanItem(OrphanEntry entry)
    {
        Entry = entry;
    }

    public OrphanEntry Entry { get; }
    public string FolderName => Entry.FolderName;
    public string SizeFormatted => LayoutInspector.FormatBytes(Entry.SizeBytes);
    public string Reason => Entry.Reason;
    public string LastModifiedText => Entry.LastModifiedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm");

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }
}

public sealed class SelectableLanguageItem : ObservableObject
{
    private bool _isSelected;

    public SelectableLanguageItem(string code, string name, bool isSelected)
    {
        Code = code;
        Name = name;
        _isSelected = isSelected;
    }

    public string Code { get; }
    public string Name { get; }
    public string Display => $"{Code} — {Name}";

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }
}
