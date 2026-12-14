using CommunityToolkit.Mvvm.ComponentModel;
using Generator.Equals;
using NeeView.Windows.Property;
using System;
using System.Text.Json.Serialization;

namespace NeeView
{
    /// <summary>
    /// Application-wide settings of the enhance filters (filter folder, limits)
    /// </summary>
    [Equatable(Explicit = true, IgnoreInheritedMembers = true)]
    public partial class EnhanceFilterSettingConfig : ObservableObject
    {
        public const int DefaultMaxInputPixels = 4_000_000;

        [DefaultEquality] private string? _filterFolder;
        [DefaultEquality] private int _maxInputPixels = DefaultMaxInputPixels;


        /// <summary>
        /// The only folder filters are read from: every *.hlsl in it and its subfolders is listed.
        /// </summary>
        [JsonIgnore]
        [PropertyPath(FileDialogType = Windows.Controls.FileDialogType.Directory)]
        public string FilterFolder
        {
            get { return _filterFolder ?? SaveDataProfile.DefaultEnhanceFiltersFolder; }
            set { SetProperty(ref _filterFolder, (string.IsNullOrEmpty(value) || value.Trim() == SaveDataProfile.DefaultEnhanceFiltersFolder) ? null : value.Trim()); }
        }

        [JsonPropertyName(nameof(FilterFolder))]
        [PropertyMapIgnore]
        public string? FilterFolderRaw
        {
            get { return _filterFolder; }
            set { _filterFolder = value; }
        }

        /// <summary>
        /// Images with more source pixels than this are not processed (protects GPU memory)
        /// </summary>
        [PropertyMember]
        public int MaxInputPixels
        {
            get { return _maxInputPixels; }
            set { SetProperty(ref _maxInputPixels, Math.Max(1, value)); }
        }
    }
}
