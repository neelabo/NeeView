//#define LOCAL_DEBUG

using CommunityToolkit.Mvvm.ComponentModel;
using NeeLaboratory.Generators;
using NeeView.Properties;
using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;

namespace NeeView
{
    [LocalDebug]
    public partial class EffectProfile : ObservableObject, IComparable, IComparable<EffectProfile>
    {
        public static string DefaultName => TextResources.GetString("Word.Profile") + " 1";

        public EffectProfile()
        {
        }

        public EffectProfile(int id)
        {
            Id = id;
        }

        public int Id { get; set; } = 0;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(DisplayName))]
        public partial string Name { get; set; } = "";
        public string DisplayName => string.IsNullOrEmpty(Name) ? TextResources.GetString("Word.Default") : Name;

        public ImageCustomSizeConfig ImageCustomSize { get; set; } = new();
        public ImageTrimConfig ImageTrim { get; set; } = new();
        public ImageDotKeepConfig ImageDotKeep { get; set; } = new();
        public ImageResizeFilterConfig ImageResizeFilter { get; set; } = new();
        public ImageEnhanceFilterConfig ImageEnhanceFilter { get; set; } = new();
        public ImageGridConfig ImageGrid { get; set; } = new();
        public ImageEffectConfig ImageEffect { get; set; } = new();


        public void Store(Config config)
        {
            LocalDebug.WriteLine(ToString());

            ObjectMerge.Merge(ImageCustomSize, config.ImageCustomSize);
            ObjectMerge.Merge(ImageTrim, config.ImageTrim);
            ObjectMerge.Merge(ImageDotKeep, config.ImageDotKeep);
            ObjectMerge.Merge(ImageResizeFilter, config.ImageResizeFilter);
            ObjectMerge.Merge(ImageEnhanceFilter, config.ImageEnhanceFilter);
            ObjectMerge.Merge(ImageGrid, config.ImageGrid);
            ObjectMerge.Merge(ImageEffect, config.ImageEffect);
        }

        public void Restore(Config config)
        {
            LocalDebug.WriteLine(ToString());

            ObjectMerge.Merge(config.ImageCustomSize, ImageCustomSize);
            ObjectMerge.Merge(config.ImageTrim, ImageTrim);
            ObjectMerge.Merge(config.ImageDotKeep, ImageDotKeep);
            ObjectMerge.Merge(config.ImageResizeFilter, ImageResizeFilter);
            ObjectMerge.Merge(config.ImageEnhanceFilter, ImageEnhanceFilter);
            ObjectMerge.Merge(config.ImageGrid, ImageGrid);
            ObjectMerge.Merge(config.ImageEffect, ImageEffect);
        }

        public bool ValueEquals(EffectProfile? other)
        {
            if (ReferenceEquals(null, other)) return false;
            if (ReferenceEquals(this, other)) return true;

            return other.GetType() == this.GetType()
                && Equals(this.Id, other.Id)
                && Equals(this.Name, other.Name)
                && Equals(this.ImageCustomSize, other.ImageCustomSize)
                && Equals(this.ImageTrim, other.ImageTrim)
                && Equals(this.ImageDotKeep, other.ImageDotKeep)
                && Equals(this.ImageResizeFilter, other.ImageResizeFilter)
                && Equals(this.ImageEnhanceFilter, other.ImageEnhanceFilter)
                && Equals(this.ImageGrid, other.ImageGrid)
                && Equals(this.ImageEffect, other.ImageEffect)
                ;
        }

        public override string ToString()
        {
            return $"{Id}: {DisplayName}";
        }

        #region IComparable

        public int CompareTo(EffectProfile? other)
        {
            if (other == null)
            {
                return 1;
            }

            if (other.Id == 0)
            {
                return this.Id == 0 ? 0 : 1;
            }
            else if (this.Id == 0)
            {
                return -1;
            }

            return this.Name.CompareTo(other.Name);
        }

        public int CompareTo(object? obj)
        {
            return CompareTo(obj as EffectProfile);
        }

        #endregion IComparable
    }


    public class EffectProfileEqualityComparer : IEqualityComparer<EffectProfile>
    {
        public bool Equals(EffectProfile? x, EffectProfile? y)
        {
            if (ReferenceEquals(x, y)) return true;
            if (x is null || y is null) return false;

            return x.ValueEquals(y);
        }

        public int GetHashCode([DisallowNull] EffectProfile obj)
        {
            var hashCode = new HashCode();

            hashCode.Add(obj.GetType());
            hashCode.Add(obj.Id);
            hashCode.Add(obj.Name);
            hashCode.Add(obj.ImageCustomSize);
            hashCode.Add(obj.ImageTrim);
            hashCode.Add(obj.ImageDotKeep);
            hashCode.Add(obj.ImageResizeFilter);
            hashCode.Add(obj.ImageEnhanceFilter);
            hashCode.Add(obj.ImageGrid);
            hashCode.Add(obj.ImageEffect);
            return hashCode.ToHashCode();
        }
    }

}
