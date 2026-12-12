using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NeeLaboratory.ComponentModel;
using NeeView.Properties;
using NeeView.SuperResolution;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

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
        private List<SuperResolutionFilterItem> _filters = new();
        private SuperResolutionFilterItem? _selectedFilter;
        private SrEffect? _parameterSource;
        private bool _disposedValue;

        public SuperResolutionLayerDocument(SuperResolutionLayer layer)
        {
            _config = Config.Current.SuperResolution;
            _layer = layer;

            _disposables.Add(layer.SubscribePropertyChanged(nameof(SuperResolutionLayer.IsEnabled),
                (s, e) => OnPropertyChanged(nameof(IsEnabled))));

            _disposables.Add(layer.SubscribePropertyChanged(nameof(SuperResolutionLayer.EffectId),
                (s, e) => UpdateSelectedFilter()));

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

        public List<SuperResolutionFilterItem> Filters => _filters;

        public SuperResolutionFilterItem? SelectedFilter
        {
            get => _selectedFilter;
            set
            {
                // The ComboBox clears its selection while the list is replaced: keep the setting.
                if (value is null) return;
                _layer.EffectId = value.Id;
            }
        }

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
        /// Reads the filter list again
        /// </summary>
        private void Update()
        {
            if (_disposedValue) return;

            var service = SuperResolutionService.Current;
            var filters = service.Library.Entries
                .Select(e => SuperResolutionFilterItem.Create(e, service.GetError(e) is not null))
                .ToList();

            // Keep an item for a filter that is gone, so the selection does not look empty.
            if (!IsFilterEmpty && !filters.Any(IsCurrentFilter))
            {
                filters.Add(SuperResolutionFilterItem.CreateMissing(_layer.EffectId));
            }

            // Clear the selection before replacing the list. If the ComboBox drops the selection by itself,
            // it does not take the new item afterwards and stays blank.
            _selectedFilter = null;
            OnPropertyChanged(nameof(SelectedFilter));
            _filters = filters;
            OnPropertyChanged(nameof(Filters));
            _selectedFilter = filters.FirstOrDefault(IsCurrentFilter);
            OnPropertyChanged(nameof(SelectedFilter));
            OnPropertyChanged(nameof(IsFilterEmpty));

            UpdateFilterState();
        }

        private void UpdateSelectedFilter()
        {
            _selectedFilter = _filters.FirstOrDefault(IsCurrentFilter);
            OnPropertyChanged(nameof(SelectedFilter));
            OnPropertyChanged(nameof(IsFilterEmpty));

            UpdateFilterState();

            // Rebuild the list when the new filter is not in it, or a "not found" item is no longer needed.
            // Deferred because this may run while the ComboBox is changing its selection.
            if ((_selectedFilter is null && !IsFilterEmpty) || _filters.Any(e => e.IsMissing && e != _selectedFilter))
            {
                AppDispatcher.BeginInvoke(Update);
            }
        }

        private bool IsCurrentFilter(SuperResolutionFilterItem item)
        {
            return string.Equals(item.Id, _layer.EffectId, StringComparison.OrdinalIgnoreCase);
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
    /// An item of the filter list of a layer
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
