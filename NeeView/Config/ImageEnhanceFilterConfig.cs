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
    /// Enhance filter settings of the effect panel: a chain of GPU HLSL filters (AI upscaling, descreening,
    /// artifact removal, sharpening...). Each filter's own conditions decide whether it runs.
    /// Stored per effect profile; application-wide settings are in <see cref="EnhanceFilterSettingConfig"/>.
    /// </summary>
    /// <remarks>
    /// Collections are <see cref="ObservableCollectionEx{T}"/> of plain objects so that
    /// <see cref="ObjectMerge"/> (used by effect profiles) deep-copies them with a single Reset.
    /// Any change of a layer or of a parameter value raises PropertyChanged(nameof(Layers)), and
    /// any change renews <see cref="Snapshot"/> first.
    /// </remarks>
    [Equatable(Explicit = true, IgnoreInheritedMembers = true)]
    public partial class ImageEnhanceFilterConfig : ObservableObject
    {
        public const int MaxLayerCount = 10;

        [DefaultEquality] private bool _isEnabled;
        [OrderedEquality] private ObservableCollectionEx<EnhanceFilterLayer> _layers = new();
        private volatile EnhanceFilterSnapshot _snapshot = EnhanceFilterSnapshot.Empty;


        public ImageEnhanceFilterConfig()
        {
            _layers.CollectionChanged += Layers_CollectionChanged;
        }


        /// <summary>
        /// Enhance filters enabled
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
        public ObservableCollectionEx<EnhanceFilterLayer> Layers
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
        /// The layers in use, frozen at the last change: for threads other than the one that changes the settings
        /// </summary>
        [JsonIgnore]
        [PropertyMapIgnore]
        public EnhanceFilterSnapshot Snapshot => _snapshot;

        /// <summary>
        /// True when enabled and at least one layer is in use
        /// </summary>
        [JsonIgnore]
        [PropertyMapIgnore]
        public bool IsActive => _snapshot.IsActive;


        public int GetEnvironmentHashCode() => _snapshot.GetEnvironmentHashCode();

        /// <summary>
        /// True when the layer is applied to the pages: the filters and the layer are enabled, and a filter is chosen
        /// </summary>
        public bool IsUsable(EnhanceFilterLayer layer)
        {
            return _isEnabled && layer.IsEnabled && !string.IsNullOrEmpty(layer.EffectId);
        }

        public bool CanCreateNew()
        {
            return _layers.Count < MaxLayerCount;
        }

        /// <summary>
        /// Adds an empty layer at the end (layers are applied from the top)
        /// </summary>
        public EnhanceFilterLayer? CreateNew()
        {
            if (!CanCreateNew()) return null;

            var layer = new EnhanceFilterLayer();
            _layers.Add(layer);
            return layer;
        }

        public bool CanMoveUp(EnhanceFilterLayer layer)
        {
            return IndexOfLayer(layer) > 0;
        }

        public void MoveUp(EnhanceFilterLayer layer)
        {
            if (!CanMoveUp(layer)) return;

            var index = IndexOfLayer(layer);
            _layers.Move(index, index - 1);
        }

        public bool CanMoveDown(EnhanceFilterLayer layer)
        {
            var index = IndexOfLayer(layer);
            return index >= 0 && index < _layers.Count - 1;
        }

        public void MoveDown(EnhanceFilterLayer layer)
        {
            if (!CanMoveDown(layer)) return;

            var index = IndexOfLayer(layer);
            _layers.Move(index, index + 1);
        }

        public bool CanDelete(EnhanceFilterLayer layer)
        {
            return IndexOfLayer(layer) >= 0;
        }

        public void Delete(EnhanceFilterLayer layer)
        {
            if (!CanDelete(layer)) return;

            _layers.RemoveAt(IndexOfLayer(layer));
        }

        // Layers compare by value (two new layers are equal), so look for the instance itself.
        private int IndexOfLayer(EnhanceFilterLayer layer)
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
                foreach (EnhanceFilterLayer layer in e.OldItems) layer.PropertyChanged -= Layer_PropertyChanged;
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

        protected override void OnPropertyChanged(PropertyChangedEventArgs e)
        {
            // On the thread that changed the settings, before the handlers that read it.
            _snapshot = CreateSnapshot();
            base.OnPropertyChanged(e);
        }

        private EnhanceFilterSnapshot CreateSnapshot()
        {
            var layers = _layers
                .Where(IsUsable)
                .Select(e => new EnhanceFilterLayerSnapshot(e.EffectId, e.GetParameterDictionary(), e.GetEnvironmentHashCode()))
                .ToList();
            return layers.Count > 0 ? new EnhanceFilterSnapshot(layers) : EnhanceFilterSnapshot.Empty;
        }
    }


    /// <summary>
    /// One enhance filter layer
    /// </summary>
    [Equatable(Explicit = true, IgnoreInheritedMembers = true)]
    public partial class EnhanceFilterLayer : ObservableObject
    {
        [DefaultEquality] private bool _isEnabled = true;
        [DefaultEquality] private string _effectId = "";
        [OrderedEquality] private ObservableCollectionEx<EnhanceFilterParameter> _parameters = new();


        public EnhanceFilterLayer()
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
        /// Filter ID: path relative to the filter folder without extension, e.g. "Demo/Upscale_x2"
        /// </summary>
        public string EffectId
        {
            get { return _effectId; }
            set { SetProperty(ref _effectId, value ?? ""); }
        }

        /// <summary>
        /// Parameter values by //!PARAMETER variable name (missing values use the filter defaults)
        /// </summary>
        public ObservableCollectionEx<EnhanceFilterParameter> Parameters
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
                _parameters.Add(new EnhanceFilterParameter { Name = name, Value = value });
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
                foreach (EnhanceFilterParameter p in e.OldItems) p.PropertyChanged -= Parameter_PropertyChanged;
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
    /// A parameter value of an enhance filter layer
    /// </summary>
    [Equatable(Explicit = true, IgnoreInheritedMembers = true)]
    public partial class EnhanceFilterParameter : ObservableObject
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
