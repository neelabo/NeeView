using CommunityToolkit.Mvvm.ComponentModel;
using Generator.Equals;
using NeeView.Windows.Property;
using System;
using System.Text.Json.Serialization;

namespace NeeView
{
    /// <summary>
    /// Application-wide settings of the super-resolution filters (shader folder, limits)
    /// </summary>
    [Equatable(Explicit = true, IgnoreInheritedMembers = true)]
    public partial class ShaderConfig : ObservableObject
    {
        public const int DefaultMaxInputPixels = 4_000_000;

        [DefaultEquality] private string? _shaderFolder;
        [DefaultEquality] private int _maxInputPixels = DefaultMaxInputPixels;


        /// <summary>
        /// User filter folder. The bundled filter folder is always scanned too; a user filter with the same ID overrides it.
        /// </summary>
        [JsonIgnore]
        [PropertyPath(FileDialogType = Windows.Controls.FileDialogType.Directory)]
        public string ShaderFolder
        {
            get { return _shaderFolder ?? SaveDataProfile.DefaultShadersFolder; }
            set { SetProperty(ref _shaderFolder, (string.IsNullOrEmpty(value) || value.Trim() == SaveDataProfile.DefaultShadersFolder) ? null : value.Trim()); }
        }

        [JsonPropertyName(nameof(ShaderFolder))]
        [PropertyMapIgnore]
        public string? ShaderFolderRaw
        {
            get { return _shaderFolder; }
            set { _shaderFolder = value; }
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
