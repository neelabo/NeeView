using CommunityToolkit.Mvvm.ComponentModel;
using Generator.Equals;
using NeeView.Collections.ObjectModel;
using NeeView.Windows.Property;
using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using System.Text.Json.Serialization;

namespace NeeView
{
    /// <summary>
    /// Super-resolution filter settings of the effect panel (GPU HLSL effect chain applied when an image is upscaled).
    /// Stored per effect profile; application-wide settings are in <see cref="ShaderConfig"/>.
    /// </summary>
    /// <remarks>
    /// Collections are <see cref="ObservableCollectionEx{T}"/> of plain objects so that
    /// <see cref="ObjectMerge"/> (used by effect profiles) deep-copies them with a single Reset.
    /// Any change of a layer or of a parameter value raises PropertyChanged(nameof(Layers)).
    /// </remarks>
    [Equatable(Explicit = true, IgnoreInheritedMembers = true)]
    public partial class SuperResolutionConfig : ObservableObject
    {
        public const int MaxLayerCount = 10;

        [DefaultEquality] private bool _isEnabled;
        [OrderedEquality] private ObservableCollectionEx<SuperResolutionLayer> _layers = new();


        public SuperResolutionConfig()
        {
            _layers.CollectionChanged += Layers_CollectionChanged;
        }


        /// <summary>
        /// Super-resolution enabled
        /// </summary>
        [PropertyMember]
        public bool IsEnabled
        {
            get { return _isEnabled; }
            set { SetProperty(ref _isEnabled, value); }
        }

        /// <summary>
        /// Filter layers, applied in order
        /// </summary>
        [PropertyMapIgnore]
        public ObservableCollectionEx<SuperResolutionLayer> Layers
        {
            get { return _layers; }
            set
            {
                if (_layers != value)
                {
                    _layers.CollectionChanged -= Layers_CollectionChanged;
                    foreach (var layer in _layers) layer.PropertyChanged -= Layer_PropertyChanged;
                    _layers = value ?? new();
                    _layers.CollectionChanged += Layers_CollectionChanged;
                    foreach (var layer in _layers) layer.PropertyChanged += Layer_PropertyChanged;
                    OnPropertyChanged();
                }
            }
        }

        /// <summary>
        /// True when enabled and at least one layer is enabled
        /// </summary>
        [JsonIgnore]
        [PropertyMapIgnore]
        public bool IsActive => _isEnabled && _layers.Any(e => e.IsEnabled && !string.IsNullOrEmpty(e.EffectId));


        public int GetEnvironmentHashCode()
        {
            var hash = new HashCode();
            hash.Add(IsActive);
            if (IsActive)
            {
                foreach (var layer in _layers.Where(e => e.IsEnabled))
                {
                    hash.Add(layer.GetEnvironmentHashCode());
                }
            }
            return hash.ToHashCode();
        }

        public bool CanCreateNew()
        {
            return _layers.Count < MaxLayerCount;
        }

        /// <summary>
        /// Adds an empty layer at the end (layers are applied from the top)
        /// </summary>
        public SuperResolutionLayer? CreateNew()
        {
            if (!CanCreateNew()) return null;

            var layer = new SuperResolutionLayer();
            _layers.Add(layer);
            return layer;
        }

        public bool CanMoveUp(SuperResolutionLayer layer)
        {
            return IndexOfLayer(layer) > 0;
        }

        public void MoveUp(SuperResolutionLayer layer)
        {
            if (!CanMoveUp(layer)) return;

            var index = IndexOfLayer(layer);
            _layers.Move(index, index - 1);
        }

        public bool CanMoveDown(SuperResolutionLayer layer)
        {
            var index = IndexOfLayer(layer);
            return index >= 0 && index < _layers.Count - 1;
        }

        public void MoveDown(SuperResolutionLayer layer)
        {
            if (!CanMoveDown(layer)) return;

            var index = IndexOfLayer(layer);
            _layers.Move(index, index + 1);
        }

        public bool CanDelete(SuperResolutionLayer layer)
        {
            return IndexOfLayer(layer) >= 0;
        }

        public void Delete(SuperResolutionLayer layer)
        {
            if (!CanDelete(layer)) return;

            _layers.RemoveAt(IndexOfLayer(layer));
        }

        // Layers compare by value (two new layers are equal), so look for the instance itself.
        private int IndexOfLayer(SuperResolutionLayer layer)
        {
            for (int i = 0; i < _layers.Count; i++)
            {
                if (ReferenceEquals(_layers[i], layer)) return i;
            }
            return -1;
        }

        private void Layers_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            // Reset (ObjectMerge, Clear) gives no OldItems: re-subscribe everything.
            if (e.OldItems is not null)
            {
                foreach (SuperResolutionLayer layer in e.OldItems) layer.PropertyChanged -= Layer_PropertyChanged;
            }
            foreach (var layer in _layers)
            {
                layer.PropertyChanged -= Layer_PropertyChanged;
                layer.PropertyChanged += Layer_PropertyChanged;
            }
            OnPropertyChanged(nameof(Layers));
        }

        private void Layer_PropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            OnPropertyChanged(nameof(Layers));
        }
    }


    /// <summary>
    /// One super-resolution filter layer
    /// </summary>
    [Equatable(Explicit = true, IgnoreInheritedMembers = true)]
    public partial class SuperResolutionLayer : ObservableObject
    {
        [DefaultEquality] private bool _isEnabled = true;
        [DefaultEquality] private string _effectId = "";
        [OrderedEquality] private ObservableCollectionEx<SuperResolutionParameter> _parameters = new();


        public SuperResolutionLayer()
        {
            _parameters.CollectionChanged += Parameters_CollectionChanged;
        }


        /// <summary>
        /// Layer enabled
        /// </summary>
        public bool IsEnabled
        {
            get { return _isEnabled; }
            set { SetProperty(ref _isEnabled, value); }
        }

        /// <summary>
        /// Filter ID: path relative to the filter folder without extension, e.g. "Anime4K/Anime4K_Upscale_CNN_x2_M"
        /// </summary>
        public string EffectId
        {
            get { return _effectId; }
            set { SetProperty(ref _effectId, value ?? ""); }
        }

        /// <summary>
        /// Parameter values by //!PARAMETER variable name (missing values use the filter defaults)
        /// </summary>
        public ObservableCollectionEx<SuperResolutionParameter> Parameters
        {
            get { return _parameters; }
            set
            {
                if (_parameters != value)
                {
                    _parameters.CollectionChanged -= Parameters_CollectionChanged;
                    foreach (var p in _parameters) p.PropertyChanged -= Parameter_PropertyChanged;
                    _parameters = value ?? new();
                    _parameters.CollectionChanged += Parameters_CollectionChanged;
                    foreach (var p in _parameters) p.PropertyChanged += Parameter_PropertyChanged;
                    OnPropertyChanged();
                }
            }
        }

        /// <summary>
        /// Value of a parameter, or null when it is not set (the filter default applies)
        /// </summary>
        public double? GetParameter(string name)
        {
            return _parameters.FirstOrDefault(e => e.Name == name)?.Value;
        }

        /// <summary>
        /// Sets a parameter value (adds it when missing)
        /// </summary>
        public void SetParameter(string name, double value)
        {
            var parameter = _parameters.FirstOrDefault(e => e.Name == name);
            if (parameter is null)
            {
                _parameters.Add(new SuperResolutionParameter { Name = name, Value = value });
            }
            else
            {
                parameter.Value = value;
            }
        }

        /// <summary>
        /// Parameter values for the runner (later entries win over earlier ones with the same name)
        /// </summary>
        public Dictionary<string, double> GetParameterDictionary()
        {
            var dictionary = new Dictionary<string, double>();
            foreach (var p in _parameters.Where(e => !string.IsNullOrEmpty(e.Name)))
            {
                dictionary[p.Name] = p.Value;
            }
            return dictionary;
        }

        public int GetEnvironmentHashCode()
        {
            var hash = new HashCode();
            hash.Add(_effectId, StringComparer.OrdinalIgnoreCase);
            foreach (var pair in GetParameterDictionary().OrderBy(e => e.Key, StringComparer.Ordinal))
            {
                hash.Add(pair.Key);
                hash.Add(pair.Value);
            }
            return hash.ToHashCode();
        }

        private void Parameters_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            if (e.OldItems is not null)
            {
                foreach (SuperResolutionParameter p in e.OldItems) p.PropertyChanged -= Parameter_PropertyChanged;
            }
            foreach (var p in _parameters)
            {
                p.PropertyChanged -= Parameter_PropertyChanged;
                p.PropertyChanged += Parameter_PropertyChanged;
            }
            OnPropertyChanged(nameof(Parameters));
        }

        private void Parameter_PropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            OnPropertyChanged(nameof(Parameters));
        }
    }


    /// <summary>
    /// A parameter value of a super-resolution filter layer
    /// </summary>
    [Equatable(Explicit = true, IgnoreInheritedMembers = true)]
    public partial class SuperResolutionParameter : ObservableObject
    {
        [DefaultEquality] private string _name = "";
        [DefaultEquality] private double _value;

        /// <summary>
        /// //!PARAMETER variable name
        /// </summary>
        public string Name
        {
            get { return _name; }
            set { SetProperty(ref _name, value ?? ""); }
        }

        public double Value
        {
            get { return _value; }
            set { SetProperty(ref _value, value); }
        }
    }
}
