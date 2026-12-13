using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NeeLaboratory.ComponentModel;
using NeeView.Properties;
using NeeView.SuperResolution;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows.Input;

namespace NeeView
{
    /// <summary>
    /// ViewModel of one super-resolution filter layer
    /// </summary>
    public partial class SuperResolutionLayerDocument : ObservableObject, IDisposable
    {
        private readonly SuperResolutionConfig _config;
        private readonly SuperResolutionLayer _layer;
        private readonly DisposableCollection _disposables = new();
        private SrEffect? _parameterSource;
        private bool _disposedValue;

        public SuperResolutionLayerDocument(SuperResolutionLayer layer)
        {
            _config = Config.Current.SuperResolution;
            _layer = layer;

            _disposables.Add(layer.SubscribePropertyChanged(nameof(SuperResolutionLayer.IsEnabled),
                (s, e) => OnPropertyChanged(nameof(IsEnabled))));

            // Deferred: this may run while a menu item of this layer is being clicked.
            _disposables.Add(layer.SubscribePropertyChanged(nameof(SuperResolutionLayer.EffectId),
                (s, e) => AppDispatcher.BeginInvoke(Update)));

            _disposables.Add(layer.SubscribePropertyChanged(nameof(SuperResolutionLayer.Parameters),
                (s, e) => UpdateParameterValues()));

            _disposables.Add(_config.Layers.SubscribeCollectionChanged(
                (s, e) => UpdateCanExecute()));

            // Refresh button, or the user filter folder was changed.
            _disposables.Add(SuperResolutionService.Current.SubscribeEffectsChanged(
                (s, e) => AppDispatcher.BeginInvoke(Update)));

            // A filter failed to compile while a page was made.
            _disposables.Add(SuperResolutionService.Current.SubscribeCompileErrorsChanged(
                (s, e) => AppDispatcher.BeginInvoke(Update)));

            UpdateCanExecute();
            Update();
        }


        public bool IsEnabled
        {
            get => _layer.IsEnabled;
            set => _layer.IsEnabled = value;
        }

        /// <summary>
        /// The filter menu: a submenu per folder, then the filters of the folder (as in Magpie)
        /// </summary>
        [ObservableProperty]
        public partial List<SuperResolutionFilterNode> FilterMenu { get; private set; } = new();

        /// <summary>
        /// Name of the selected filter, or null when no filter is selected
        /// </summary>
        [ObservableProperty]
        public partial string? FilterName { get; private set; }

        public string FilterId => _layer.EffectId;

        public bool IsFilterEmpty => string.IsNullOrEmpty(_layer.EffectId);

        /// <summary>
        /// Why the selected filter cannot be used, or null
        /// </summary>
        [ObservableProperty]
        public partial string? StatusMessage { get; private set; }

        /// <summary>
        /// Error of the filter file, or null
        /// </summary>
        [ObservableProperty]
        public partial string? StatusDetail { get; private set; }

        [ObservableProperty]
        public partial List<SuperResolutionParameterItem> Parameters { get; private set; } = new();

        [ObservableProperty]
        [NotifyCanExecuteChangedFor(nameof(MoveUpCommand))]
        public partial bool CanMoveUp { get; private set; }

        [ObservableProperty]
        [NotifyCanExecuteChangedFor(nameof(MoveDownCommand))]
        public partial bool CanMoveDown { get; private set; }

        [ObservableProperty]
        [NotifyCanExecuteChangedFor(nameof(DeleteCommand))]
        public partial bool CanDelete { get; private set; }


        protected virtual void Dispose(bool disposing)
        {
            if (!_disposedValue)
            {
                if (disposing)
                {
                    _disposables.Dispose();
                }

                _disposedValue = true;
            }
        }

        public void Dispose()
        {
            Dispose(disposing: true);
            GC.SuppressFinalize(this);
        }

        [RelayCommand(CanExecute = nameof(CanMoveUp))]
        public void MoveUp()
        {
            _config.MoveUp(_layer);
        }

        [RelayCommand(CanExecute = nameof(CanMoveDown))]
        public void MoveDown()
        {
            _config.MoveDown(_layer);
        }

        [RelayCommand(CanExecute = nameof(CanDelete))]
        public void Delete()
        {
            _config.Delete(_layer);
        }

        private void UpdateCanExecute()
        {
            CanMoveUp = _config.CanMoveUp(_layer);
            CanMoveDown = _config.CanMoveDown(_layer);
            CanDelete = _config.CanDelete(_layer);
        }

        /// <summary>
        /// Reads the filter list again and rebuilds the menu (cheap: also done when the filter changes, for the check mark)
        /// </summary>
        private void Update()
        {
            if (_disposedValue) return;

            var service = SuperResolutionService.Current;
            var filters = service.Library.Entries
                .Select(e => SuperResolutionFilterItem.Create(e, service.GetError(e) is not null))
                .ToList();

            FilterMenu = SuperResolutionFilterNode.Build(filters, _layer.EffectId, id => _layer.EffectId = id, NaturalSort.Comparer);

            var current = filters.FirstOrDefault(e => string.Equals(e.Id, _layer.EffectId, StringComparison.OrdinalIgnoreCase));
            FilterName = IsFilterEmpty ? null : (current ?? SuperResolutionFilterItem.CreateMissing(_layer.EffectId)).Name;
            OnPropertyChanged(nameof(FilterId));
            OnPropertyChanged(nameof(IsFilterEmpty));

            UpdateFilterState();
        }

        private void UpdateFilterState()
        {
            var service = SuperResolutionService.Current;
            var entry = IsFilterEmpty ? null : service.Library.Find(_layer.EffectId);
            var error = entry is null ? null : service.GetError(entry);

            if (!IsFilterEmpty && entry is null)
            {
                StatusMessage = TextResources.GetFormatString("Effect.SuperResolution.NotFound", _layer.EffectId);
                StatusDetail = null;
            }
            else if (error is not null)
            {
                StatusMessage = TextResources.GetString("Effect.SuperResolution.Error");
                StatusDetail = error;
            }
            else
            {
                StatusMessage = null;
                StatusDetail = null;
            }

            UpdateParameters(entry?.Effect);
        }

        private void UpdateParameters(SrEffect? effect)
        {
            // An unchanged filter file keeps its instance: keep the rows.
            if (ReferenceEquals(effect, _parameterSource))
            {
                UpdateParameterValues();
                return;
            }

            _parameterSource = effect;
            Parameters = effect is null
                ? new()
                : effect.Parameters.Select(e => new SuperResolutionParameterItem(_layer, e)).ToList();
        }

        private void UpdateParameterValues()
        {
            foreach (var parameter in Parameters)
            {
                parameter.Update();
            }
        }
    }


    /// <summary>
    /// An item of the filter menu of a layer: a folder (a submenu) or a filter
    /// </summary>
    public class SuperResolutionFilterNode
    {
        private SuperResolutionFilterNode(string name, string? id, List<SuperResolutionFilterNode>? children, bool isChecked, ICommand? selectCommand)
        {
            Name = name;
            Id = id;
            Children = children;
            IsChecked = isChecked;
            SelectCommand = selectCommand;
        }

        public string Name { get; }

        /// <summary>
        /// Filter ID, or null for a folder
        /// </summary>
        public string? Id { get; }

        /// <summary>
        /// Items of a folder, or null for a filter
        /// </summary>
        public List<SuperResolutionFilterNode>? Children { get; }

        public bool IsFolder => Children is not null;

        /// <summary>
        /// The filter is the selected one
        /// </summary>
        public bool IsChecked { get; }

        public ICommand? SelectCommand { get; }

        public override string ToString() => Name;


        /// <summary>
        /// Builds the menu from the filter IDs (relative paths): first a submenu per folder, then the
        /// filters, each sorted by name. Folders nest as deep as the paths do.
        /// </summary>
        /// <param name="selectedId">ID of the selected filter (checked)</param>
        /// <param name="select">Called with the ID of the filter chosen in the menu</param>
        public static List<SuperResolutionFilterNode> Build(IEnumerable<SuperResolutionFilterItem> filters, string? selectedId, Action<string> select, IComparer<string> comparer)
        {
            var items = filters.Select(e => (Path: e.Id.Split('/'), Item: e)).ToList();
            return BuildLevel(items, 0, selectedId, select, comparer);
        }

        private static List<SuperResolutionFilterNode> BuildLevel(List<(string[] Path, SuperResolutionFilterItem Item)> items, int depth, string? selectedId, Action<string> select, IComparer<string> comparer)
        {
            var folders = items
                .Where(e => e.Path.Length > depth + 1)
                .GroupBy(e => e.Path[depth], StringComparer.OrdinalIgnoreCase)
                .OrderBy(e => e.Key, comparer)
                .Select(e => new SuperResolutionFilterNode(e.First().Path[depth], null, BuildLevel(e.ToList(), depth + 1, selectedId, select, comparer), false, null));

            var files = items
                .Where(e => e.Path.Length == depth + 1)
                .OrderBy(e => e.Item.Name, comparer)
                .ThenBy(e => e.Item.Id, StringComparer.OrdinalIgnoreCase)
                .Select(e =>
                {
                    var id = e.Item.Id;
                    var isChecked = string.Equals(id, selectedId, StringComparison.OrdinalIgnoreCase);
                    return new SuperResolutionFilterNode(e.Item.Name, id, null, isChecked, new RelayCommand(() => select(id)));
                });

            return folders.Concat(files).ToList();
        }
    }


    /// <summary>
    /// A filter of the library, as shown to the user
    /// </summary>
    public class SuperResolutionFilterItem
    {
        private SuperResolutionFilterItem(string id, string name, bool isMissing)
        {
            Id = id;
            Name = name;
            IsMissing = isMissing;
        }

        public string Id { get; }

        public string Name { get; }

        /// <summary>
        /// The filter file does not exist
        /// </summary>
        public bool IsMissing { get; }

        /// <param name="hasError">The filter file is broken or does not compile</param>
        public static SuperResolutionFilterItem Create(SrEffectEntry entry, bool hasError)
        {
            var name = hasError
                ? entry.DisplayName + " " + TextResources.GetString("Effect.SuperResolution.ErrorSuffix")
                : entry.DisplayName;
            return new SuperResolutionFilterItem(entry.Id, name, false);
        }

        public static SuperResolutionFilterItem CreateMissing(string id)
        {
            return new SuperResolutionFilterItem(id, TextResources.GetFormatString("Effect.SuperResolution.NotFound", id), true);
        }
    }


    /// <summary>
    /// ViewModel of one filter parameter of a layer
    /// </summary>
    public partial class SuperResolutionParameterItem : ObservableObject
    {
        private readonly SuperResolutionLayer _layer;
        private readonly SrParameter _parameter;

        public SuperResolutionParameterItem(SuperResolutionLayer layer, SrParameter parameter)
        {
            _layer = layer;
            _parameter = parameter;
        }


        public string Label => _parameter.Label;

        public double Minimum => _parameter.Min;

        public double Maximum => _parameter.Max;

        public bool IsSnapToTick => _parameter.Step > 0.0;

        public double TickFrequency => Math.Max(_parameter.Step, 0.0);

        public double SmallChange => _parameter.Step > 0.0 ? _parameter.Step : (Maximum - Minimum) / 100.0;

        public double LargeChange => Math.Max(SmallChange, (Maximum - Minimum) / 10.0);

        /// <summary>
        /// The value the filter runs with: the layer setting (or the default) within the range of the filter
        /// </summary>
        public double Value
        {
            get => Normalize(_layer.GetParameter(_parameter.Name) ?? _parameter.Default);
            set
            {
                var newValue = Normalize(value);
                if (newValue == Value) return;
                _layer.SetParameter(_parameter.Name, newValue);
            }
        }

        public string ValueText => Value.ToString("0.#####", CultureInfo.InvariantCulture);

        private bool IsModified => _layer.GetParameter(_parameter.Name) is double value && value != _parameter.Default;


        /// <summary>
        /// Back to the filter default
        /// </summary>
        [RelayCommand(CanExecute = nameof(IsModified))]
        public void Reset()
        {
            // Removed rather than set, so that the setting follows the default of the filter file.
            for (int i = _layer.Parameters.Count - 1; i >= 0; i--)
            {
                if (_layer.Parameters[i].Name == _parameter.Name)
                {
                    _layer.Parameters.RemoveAt(i);
                }
            }
        }

        public void Update()
        {
            OnPropertyChanged(nameof(Value));
            OnPropertyChanged(nameof(ValueText));
            ResetCommand.NotifyCanExecuteChanged();
        }

        private double Normalize(double value)
        {
            // Rounding removes the noise of slider steps (0.30000000000000004).
            var rounded = _parameter.Type == SrParameterType.Int ? Math.Round(value) : Math.Round(value, 10);
            return Math.Clamp(rounded, Minimum, Maximum);
        }
    }
}
