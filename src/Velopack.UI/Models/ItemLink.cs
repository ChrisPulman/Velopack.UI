// <copyright file="ItemLink.cs" company="Chris Pulman">
// Copyright (c) 2019-2026 Chris Pulman and contributors. All rights reserved.
// Chris Pulman and contributors licenses this file to you under the MIT license.
// See the LICENSE file in the project root for full license information.
// </copyright>

using System.Collections.ObjectModel;
using System.Drawing;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Versioning;
using System.Text.Json.Serialization;
using System.Windows.Media;
using ReactiveUI;
using ReactiveUI.SourceGenerators;
using Velopack.UI.Helpers;
using static Velopack.UI.Helpers.IconHelper;

namespace Velopack.UI;

/// <summary>
/// ItemLink.
/// </summary>
/// <seealso cref="CrissCross.RxObject" />
[SupportedOSPlatform("windows10.0.19041.0")]
public partial class ItemLink : CrissCross.RxObject
{
    private static readonly ItemLink DummyChild = new();

    [DataMember]
    private ObservableCollection<ItemLink> children = [];

    [DataMember]
    [Reactive]
    private bool isSelected;
    private string? sourceFilepath;
    private string? filename;

    /// <summary>
    /// Initializes a new instance of the <see cref="ItemLink"/> class.
    /// </summary>
    public ItemLink()
    {
    }

    /// <summary>
    /// Gets or sets the logical child items of this object.
    /// </summary>
    public ObservableCollection<ItemLink> Children
    {
        get => this.children;
        set => this.RaiseAndSetIfChanged(ref this.children, value);
    }

    /// <summary>
    /// Gets the file dimension.
    /// </summary>
    /// <value>The file dimension.</value>
    [DataMember]
    public double FileDimension { get; internal set; }

    /// <summary>
    /// Gets the file icon.
    /// </summary>
    /// <value>The file icon.</value>
    [JsonIgnore]
    public ImageSource? FileIcon
    {
        get
        {
            try
            {
                Icon? icon = null;

                if (this.IsDirectory && this.IsExpanded)
                {
                    icon = GetFolderIcon(IconSize.Large, FolderType.Open);
                }
                else if (this.IsDirectory && !this.IsExpanded)
                {
                    icon = GetFolderIcon(IconSize.Large, FolderType.Closed);
                }
                else if (File.Exists(this.SourceFilepath))
                {
                    icon = Icon.ExtractAssociatedIcon(this.SourceFilepath);
                }
                else
                {
                    return FindIconForFilename(Path.GetFileName(this.SourceFilepath), true);
                }

                if (icon == null)
                {
                    return null;
                }

                using (icon)
                {
                    return icon.ToImageSource();
                }
            }
            catch
            {
                // TODO - Get default icon
                return null;
            }
        }
    }

    /// <summary>
    /// Gets or sets the filename.
    /// </summary>
    /// <value>The filename.</value>
    [DataMember]
    public string Filename
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(this.OutputFilename))
            {
                return this.OutputFilename;
            }

            if (!string.IsNullOrWhiteSpace(this.SourceFilepath))
            {
                return Path.GetFileName(this.SourceFilepath);
            }

            return "no_namefile";
        }

        set
        {
            this.OutputFilename = value;
            this.RaiseAndSetIfChanged(ref this.filename, value);
        }
    }

    /// <summary>
    /// Gets a value indicating whether returns true if this object's Children have not yet been populated.
    /// </summary>
    [JsonIgnore]
    public bool HasDummyChild => this.Children.Count == 1 && this.Children[0] == DummyChild;

    /// <summary>
    /// Gets or sets a value indicating whether this instance is directory.
    /// </summary>
    /// <value><c>true</c> if this instance is directory; otherwise, <c>false</c>.</value>
    [DataMember]
    public bool IsDirectory { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether gets/sets whether the TreeViewItem associated with this object is expanded.
    /// </summary>
    [DataMember]
    public bool IsExpanded
    {
        get => this.IsExpanded1;

        set
        {
            if (value != this.IsExpanded1)
            {
                this.IsExpanded1 = value;
                this.RaisePropertyChanged(nameof(this.IsExpanded));
                this.RaisePropertyChanged(nameof(this.FileIcon));
            }

            // Lazy load the child items, if necessary.
            if (!this.HasDummyChild)
            {
                return;
            }

            this.Children.Remove(DummyChild);
            this.LoadChildren();
        }
    }

    /// <summary>
    /// Gets a value indicating whether fixed folder. Can't remove or move.
    /// </summary>
    [DataMember]
    public bool IsRootBase { get; internal set; }

    /// <summary>
    /// Gets the last edit.
    /// </summary>
    /// <value>The last edit.</value>
    [DataMember]
    public string? LastEdit { get; internal set; }

    /// <summary>
    /// Gets the output filename.
    /// </summary>
    /// <value>The output filename.</value>
    [DataMember]
    public string? OutputFilename { get; internal set; }

    /// <summary>
    /// Gets or sets filepath of linked source file. Absolute ?.
    /// </summary>
    [DataMember]
    public string? SourceFilepath
    {
        get => this.sourceFilepath;

        set
        {
            this.sourceFilepath = value;
            this.RaisePropertyChanged(nameof(this.SourceFilepath));
            if (string.IsNullOrWhiteSpace(value))
            {
                return;
            }

            this.RaisePropertyChanged(nameof(this.Filename));
            try
            {
                var fa = File.GetAttributes(value);
                if ((fa & FileAttributes.Directory) != 0)
                {
                    this.SetDirectoryInfo(value);
                    return;
                }

                var fileInfo = new FileInfo(value);
                this.LastEdit = fileInfo.LastWriteTime.ToString();
                this.FileDimension = fileInfo.Length;
            }
            catch
            {
            }
        }
    }

    private bool IsExpanded1 { get; set; }

    /// <summary>
    /// Gets the parent.
    /// </summary>
    /// <param name="root">The root.</param>
    /// <returns>Elements of type ItemLink.</returns>
    public ItemLink GetParent(ObservableCollection<ItemLink> root)
    {
        ArgumentNullException.ThrowIfNull(root);

        foreach (var node in root)
        {
            var p = FindParent(this, node);
            if (p != null)
            {
                return p;
            }
        }

        return default!;
    }

    /// <summary>
    /// Invoked when the child items need to be loaded on demand. Subclasses can override this to
    /// populate the Children collection.
    /// </summary>
    protected virtual void LoadChildren()
    {
    }

    private static ItemLink FindParent(ItemLink link, ItemLink node)
    {
        if (node.Children != null)
        {
            if (node.Children.Contains(link))
            {
                return node;
            }

            foreach (var child in node.Children)
            {
                var p = FindParent(link, child);
                if (p != null)
                {
                    return p;
                }
            }
        }

        return default!;
    }

    private static string? GetDirectoryName(string relativeOutputPath)
    {
        var directories = relativeOutputPath.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);

        return directories.Length > 0 ? directories[^1] : null;
    }

    private void SetDirectoryInfo(string folderPath)
    {
        var dirInfo = new DirectoryInfo(folderPath);
        this.LastEdit = dirInfo.LastWriteTime.ToString();
        long size = 0;
        foreach (var file in dirInfo.EnumerateFiles("*.*", SearchOption.AllDirectories))
        {
            size = checked(size + file.Length);
        }

        this.FileDimension = size;
    }
}
