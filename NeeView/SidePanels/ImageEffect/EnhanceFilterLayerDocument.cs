using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NeeLaboratory.ComponentModel;
using NeeView.Properties;
using NeeView.EnhanceFilters;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows.Input;
using System.Windows.Threading;

namespace NeeView
{
    /// <summary>
    /// ViewModel of one enhance filter layer
    /// </summary>
    public partial class EnhanceFilterLayerDocument : ObservableObject, IDisposable
    {
        private readonly ImageEnhanceFilterConfig _config;
        private readonly EnhanceFilterLayer _layer;
        private readonly DisposableCollection _disposables = new();
        private static readonly TimeSpan StatusUpdateInterval = TimeSpan.FromMilliseconds(200);

        private readonly DispatcherTimer _statusTimer;
        private FilterEffect? _parameterSource;
        private bool _disposedValue;

        public EnhanceFilterLayerDocument(EnhanceFilterLayer layer)
        {
            _config = Config.Current.ImageEnhanceFilter;
            _layer = layer;

            _disposables.Add(layer.SubscribePropertyChanged(nameof(EnhanceFilterLayer.IsEnabled),
                (s, e) => OnPropertyChanged(nameof(IsEnabled))));

            // Deferred: this may run while a menu item of this layer is being clicked.
            _disposables.Add(layer.SubscribePropertyChanged(nameof(EnhanceFilterLayer.EffectId),
                (s, e) => AppDispatcher.BeginInvoke(Update)));

            _disposables.Add(layer.SubscribePropertyChanged(nameof(EnhanceFilterLayer.Parameters),
                (s, e) => UpdateParameterValues()));

            _disposables.Add(_config.Layers.SubscribeCollectionChanged(
                (s, e) => UpdateCanExecute()));

            // Refresh button, or the user filter folder was changed.
            _disposables.Add(EnhanceFilterService.Current.SubscribeEffectsChanged(
                (s, e) => AppDispatcher.BeginInvoke(Update)));

            // A filter failed to compile while a page was made.
            _disposables.Add(EnhanceFilterService.Current.SubscribeCompileErrorsChanged(
                (s, e) => AppDispatcher.BeginInvoke(Update)));

            // The status follows the main page, the compilation and the settings of every layer
            // (the scale of a previous layer changes the input size of this one).
            _statusTimer = new DispatcherTimer(DispatcherPriority.Normal) { Interval = StatusUpdateInterval };
            _statusTimer.Tick += StatusTimer_Tick;

            _disposables.Add(EnhanceFilterViewState.Current.SubscribeChanged(
                (s, e) => RequestStatusUpdate()));

            // Very frequent while compiling: coalesced by the timer.
            _disposables.Add(EnhanceFilterService.Current.SubscribeCompileStateChanged(
                (s, e) => AppDispatcher.BeginInvoke(RequestStatusUpdate)));

            _disposables.Add(EnhanceFilterService.Current.SubscribeCompileCompleted(
                (s, e) => AppDispatcher.BeginInvoke(UpdateStatus)));

            _disposables.Add(_config.SubscribePropertyChanged(nameof(ImageEnhanceFilterConfig.Layers),
                (s, e) => RequestStatusUpdate()));

            _disposables.Add(_config.SubscribePropertyChanged(nameof(ImageEnhanceFilterConfig.IsEnabled),
                (s, e) => RequestStatusUpdate()));

            UpdateCanExecute();
            Update();
        }


        public bool IsEnabled
        {
            get => _layer.IsEnabled;
            set => _layer.IsEnabled = value;
        }

        /// <summary>
        /// The filter menu: a submenu per folder, then the filters of the folder
        /// </summary>
        [ObservableProperty]
        public partial List<EnhanceFilterMenuNode> FilterMenu { get; private set; } = new();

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
        /// Details of the status (tooltip): the error of the filter file or the condition of the filter, or null
        /// </summary>
        [ObservableProperty]
        public partial string? StatusDetail { get; private set; }

        /// <summary>
        /// Kind of the status message, to choose its color
        /// </summary>
        [ObservableProperty]
        public partial EnhanceFilterStatusKind StatusKind { get; private set; }

        [ObservableProperty]
        public partial List<EnhanceFilterParameterItem> Parameters { get; private set; } = new();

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
                    _statusTimer.Stop();
                    _statusTimer.Tick -= StatusTimer_Tick;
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

            var service = EnhanceFilterService.Current;
            var filters = service.Library.Entries
                .Select(e => EnhanceFilterChoice.Create(e, service.GetError(e) is not null))
                .ToList();

            FilterMenu = EnhanceFilterMenuNode.Build(filters, _layer.EffectId, id => _layer.EffectId = id, NaturalSort.Comparer);

            var current = filters.FirstOrDefault(e => string.Equals(e.Id, _layer.EffectId, StringComparison.OrdinalIgnoreCase));
            FilterName = IsFilterEmpty ? null : (current ?? EnhanceFilterChoice.CreateMissing(_layer.EffectId)).Name;
            OnPropertyChanged(nameof(FilterId));
            OnPropertyChanged(nameof(IsFilterEmpty));

            UpdateFilterState();
        }

        private void UpdateFilterState()
        {
            var entry = IsFilterEmpty ? null : EnhanceFilterService.Current.Library.Find(_layer.EffectId);

            UpdateStatus();
            UpdateParameters(entry?.Effect);
        }

        /// <summary>
        /// Requests <see cref="UpdateStatus"/>, at most once per <see cref="StatusUpdateInterval"/>. UI thread only.
        /// </summary>
        private void RequestStatusUpdate()
        {
            if (_disposedValue) return;
            if (_statusTimer.IsEnabled) return;

            _statusTimer.Start();
        }

        private void StatusTimer_Tick(object? sender, EventArgs e)
        {
            _statusTimer.Stop();
            UpdateStatus();
        }

        /// <summary>
        /// Updates the status message from what this layer does on the main page. Does not touch the menu or the parameters.
        /// </summary>
        private void UpdateStatus()
        {
            if (_disposedValue) return;

            var state = EnhanceFilterViewState.Current.GetLayerStates(_config)
                .FirstOrDefault(e => ReferenceEquals(e.Layer, _layer));

            switch (state?.Status)
            {
                case EnhanceFilterLayerStatus.NotFound:
                    SetStatus(EnhanceFilterStatusKind.Alert, TextResources.GetFormatString("Effect.EnhanceFilter.NotFound", _layer.EffectId), null);
                    break;

                case EnhanceFilterLayerStatus.Error:
                    SetStatus(EnhanceFilterStatusKind.Alert, TextResources.GetString("Effect.EnhanceFilter.Error"), state.Error);
                    break;

                case EnhanceFilterLayerStatus.Compiling:
                    var message = state.PassCount > 0
                        ? string.Format(CultureInfo.InvariantCulture, TextResources.GetString("Effect.EnhanceFilter.Status.CompilingProgress"), state.CompiledPassCount, state.PassCount)
                        : TextResources.GetString("Effect.EnhanceFilter.Status.Compiling");
                    SetStatus(EnhanceFilterStatusKind.Info, message, state.Runs == false ? CreateConditionText(state) : null);
                    break;

                case EnhanceFilterLayerStatus.TooLarge:
                    SetStatus(EnhanceFilterStatusKind.Info, TextResources.GetString("Effect.EnhanceFilter.Status.TooLarge"), null);
                    break;

                case EnhanceFilterLayerStatus.Skipped:
                    SetStatus(EnhanceFilterStatusKind.Info, TextResources.GetString("Effect.EnhanceFilter.Status.Skipped"), CreateConditionText(state));
                    break;

                case EnhanceFilterLayerStatus.Waiting:
                    SetStatus(EnhanceFilterStatusKind.Info, TextResources.GetString("Effect.EnhanceFilter.Status.Waiting"), state.Condition is null ? null : CreateConditionText(state));
                    break;

                case EnhanceFilterLayerStatus.Processing:
                    SetStatus(EnhanceFilterStatusKind.Info, TextResources.GetString("Effect.EnhanceFilter.Status.Processing"), state.Condition is null ? null : CreateConditionText(state));
                    break;

                case EnhanceFilterLayerStatus.RunFailed:
                    SetStatus(EnhanceFilterStatusKind.Alert, TextResources.GetString("Effect.EnhanceFilter.Status.RunFailed"), state.Error);
                    break;

                case EnhanceFilterLayerStatus.Applied:
                    SetStatus(EnhanceFilterStatusKind.Applied, TextResources.GetString("Effect.EnhanceFilter.Status.Applied"), state.Condition is null ? null : CreateConditionText(state));
                    break;

                default:
                    SetStatus(EnhanceFilterStatusKind.None, null, null);
                    break;
            }
        }

        private void SetStatus(EnhanceFilterStatusKind kind, string? message, string? detail)
        {
            StatusKind = kind;
            StatusMessage = message;
            StatusDetail = detail;
        }

        private static string CreateConditionText(EnhanceFilterLayerState state)
        {
            var scale = Math.Min(state.TargetWidth / (double)state.InputWidth, state.TargetHeight / (double)state.InputHeight);
            return string.Format(CultureInfo.InvariantCulture, TextResources.GetString("Effect.EnhanceFilter.Status.Condition"),
                state.Condition, state.InputWidth, state.InputHeight, state.TargetWidth, state.TargetHeight,
                scale.ToString("0.##", CultureInfo.InvariantCulture));
        }

        private void UpdateParameters(FilterEffect? effect)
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
                : effect.Parameters.Select(e => new EnhanceFilterParameterItem(_layer, e)).ToList();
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
    /// Kind of the status message of a layer
    /// </summary>
    public enum EnhanceFilterStatusKind
    {
        None,

        /// <summary>The filter cannot be used (accent color)</summary>
        Alert,

        /// <summary>The filter does not run yet or here (gray)</summary>
        Info,

        /// <summary>The filter runs on the page (normal color)</summary>
        Applied,
    }


    /// <summary>
    /// An item of the filter menu of a layer: a folder (a submenu) or a filter
    /// </summary>
    public class EnhanceFilterMenuNode
    {
        private EnhanceFilterMenuNode(string name, string? id, List<EnhanceFilterMenuNode>? children, bool isChecked, ICommand? selectCommand)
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
        public List<EnhanceFilterMenuNode>? Children { get; }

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
        public static List<EnhanceFilterMenuNode> Build(IEnumerable<EnhanceFilterChoice> filters, string? selectedId, Action<string> select, IComparer<string> comparer)
        {
            var items = filters.Select(e => (Path: e.Id.Split('/'), Item: e)).ToList();
            return BuildLevel(items, 0, selectedId, select, comparer);
        }

        private static List<EnhanceFilterMenuNode> BuildLevel(List<(string[] Path, EnhanceFilterChoice Item)> items, int depth, string? selectedId, Action<string> select, IComparer<string> comparer)
        {
            var folders = items
                .Where(e => e.Path.Length > depth + 1)
                .GroupBy(e => e.Path[depth], StringComparer.OrdinalIgnoreCase)
                .OrderBy(e => e.Key, comparer)
                .Select(e => new EnhanceFilterMenuNode(e.First().Path[depth], null, BuildLevel(e.ToList(), depth + 1, selectedId, select, comparer), false, null));

            var files = items
                .Where(e => e.Path.Length == depth + 1)
                .OrderBy(e => e.Item.Name, comparer)
                .ThenBy(e => e.Item.Id, StringComparer.OrdinalIgnoreCase)
                .Select(e =>
                {
                    var id = e.Item.Id;
                    var isChecked = string.Equals(id, selectedId, StringComparison.OrdinalIgnoreCase);
                    return new EnhanceFilterMenuNode(e.Item.Name, id, null, isChecked, new RelayCommand(() => select(id)));
                });

            return folders.Concat(files).ToList();
        }
    }


    /// <summary>
    /// A filter of the library, as shown to the user
    /// </summary>
    public class EnhanceFilterChoice
    {
        private EnhanceFilterChoice(string id, string name, bool isMissing)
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
        public static EnhanceFilterChoice Create(FilterEntry entry, bool hasError)
        {
            var name = hasError
                ? entry.DisplayName + " " + TextResources.GetString("Effect.EnhanceFilter.ErrorSuffix")
                : entry.DisplayName;
            return new EnhanceFilterChoice(entry.Id, name, false);
        }

        public static EnhanceFilterChoice CreateMissing(string id)
        {
            return new EnhanceFilterChoice(id, TextResources.GetFormatString("Effect.EnhanceFilter.NotFound", id), true);
        }
    }


    /// <summary>
    /// ViewModel of one filter parameter of a layer
    /// </summary>
    public partial class EnhanceFilterParameterItem : ObservableObject
    {
        private readonly EnhanceFilterLayer _layer;
        private readonly FilterParameter _parameter;

        public EnhanceFilterParameterItem(EnhanceFilterLayer layer, FilterParameter parameter)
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
            var rounded = _parameter.Type == FilterParameterType.Int ? Math.Round(value) : Math.Round(value, 10);
            return Math.Clamp(rounded, Minimum, Maximum);
        }
    }
}
