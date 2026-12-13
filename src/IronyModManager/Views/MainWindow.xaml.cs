// ***********************************************************************
// Assembly         : IronyModManager
// Author           : Mario
// Created          : 01-10-2020
//
// Last Modified By : Mario
// Last Modified On : 05-20-2026
// ***********************************************************************
// <copyright file="MainWindow.xaml.cs" company="Mario">
//     Mario
// </copyright>
// <summary></summary>
// ***********************************************************************

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Reactive.Disposables;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using IronyModManager.Common;
using IronyModManager.Common.Events;
using IronyModManager.Common.Views;
using IronyModManager.DI;
using IronyModManager.Implementation.AppState;
using IronyModManager.Implementation.Hotkey;
using IronyModManager.Implementation.Overlay;
using IronyModManager.Localization;
using IronyModManager.Services.Common;
using IronyModManager.Shared;
using IronyModManager.ViewModels;
using ReactiveUI;

namespace IronyModManager.Views
{
    /// <summary>
    /// Class MainWindow.
    /// Implements the <see cref="IronyModManager.Common.Views.BaseWindow{IronyModManager.ViewModels.MainWindowViewModel}" />
    /// </summary>
    /// <seealso cref="IronyModManager.Common.Views.BaseWindow{IronyModManager.ViewModels.MainWindowViewModel}" />
    [ExcludeFromCoverage("This should be tested via functional testing.")]
    public class MainWindow : BaseWindow<MainWindowViewModel>
    {
        #region Fields

        /// <summary>
        /// The enter key gestures
        /// </summary>
        private Dictionary<string, KeyGesture> enterKeyGestures;

        /// <summary>
        /// The hotkey gestures
        /// </summary>
        private Dictionary<string, KeyGesture> hotkeyGestures;

        /// <summary>
        /// The old height
        /// </summary>
        private double? oldHeight;

        /// <summary>
        /// The old position
        /// </summary>
        private PixelPoint? oldPosition;

        /// <summary>
        /// The old width
        /// </summary>
        private double? oldWidth;

        /// <summary>
        /// The prevention shutdown flag
        /// </summary>
        private volatile bool preventShutdown;

        /// <summary>
        /// The shutdown requested
        /// </summary>
        private bool shutdownRequested;
        private bool migrationCloseRequested;
        private Exception migrationSaveFailure;

        internal bool CanCloseForMigration => IsVisible && !preventShutdown && !shutdownRequested;

        internal string TryCloseForMigration(Action<Exception> onFailure)
        {
            if (!CanCloseForMigration)
            {
                return "busy";
            }
            var closed = false;
            void ObserveClose(object sender, EventArgs args) => closed = true;

            migrationCloseRequested = true;
            migrationSaveFailure = null;
            Closed += ObserveClose;
            try
            {
                Close();
                if (migrationSaveFailure != null)
                {
                    onFailure(migrationSaveFailure);
                    return "persistenceFailure";
                }
                return closed ? "closingUnconfirmed" : "busy";
            }
            finally
            {
                Closed -= ObserveClose;
                migrationCloseRequested = false;
                migrationSaveFailure = null;
            }
        }

        /// <summary>
        /// The shut-down state
        /// </summary>
        private IShutDownState shutDownState;

        #endregion Fields

        #region Constructors

        /// <summary>
        /// Initializes a new instance of the <see cref="MainWindow" /> class.
        /// </summary>
        public MainWindow()
        {
            InitializeComponent();
#if DEBUG
            this.AttachDevTools();
#endif
        }

        #endregion Constructors

        #region Properties

        /// <summary>
        /// The actual state
        /// </summary>
        /// <value>The actual state.</value>
        public WindowState ActualState { get; set; }

        #endregion Properties

        #region Methods

        /// <summary>
        /// Gets the enter key gestures.
        /// </summary>
        /// <returns>Dictionary&lt;System.String, KeyGesture&gt;.</returns>
        protected virtual Dictionary<string, KeyGesture> GetEnterKeyGestures()
        {
            if (enterKeyGestures == null)
            {
                enterKeyGestures = new Dictionary<string, KeyGesture>();
                var manager = DIResolver.Get<IHotkeyManager>();
                foreach (var item in manager.GetEnterKeys())
                {
                    enterKeyGestures.Add(item, KeyGesture.Parse(item));
                }
            }

            return enterKeyGestures;
        }

        /// <summary>
        /// Gets the hot key gestures.
        /// </summary>
        /// <returns>Dictionary&lt;System.String, KeyGesture&gt;.</returns>
        protected virtual Dictionary<string, KeyGesture> GetHotKeyGestures()
        {
            if (hotkeyGestures == null)
            {
                hotkeyGestures = new Dictionary<string, KeyGesture>();
                var manager = DIResolver.Get<IHotkeyManager>();
                foreach (var item in manager.GetKeys())
                {
                    hotkeyGestures.Add(item, KeyGesture.Parse(item));
                }
            }

            return hotkeyGestures;
        }

        /// <summary>
        /// Initializes the enter hot keys.
        /// </summary>
        protected virtual void InitializeEnterHotKeys()
        {
            KillHotkeys(GetEnterKeyGestures());
            foreach (var item in GetEnterKeyGestures())
            {
                var vm = ViewModel;
                KeyBindings.Add(new KeyBinding { Command = vm!.RegisterHotkeyCommand, CommandParameter = item.Key, Gesture = item.Value });
            }
        }

        /// <summary>
        /// Initializes the hotkeys.
        /// </summary>
        protected virtual void InitializeHotKeys()
        {
            KillHotkeys(GetHotKeyGestures());
            foreach (var item in GetHotKeyGestures())
            {
                var vm = ViewModel;
                KeyBindings.Add(new KeyBinding { Command = vm!.RegisterHotkeyCommand, CommandParameter = item.Key, Gesture = item.Value });
            }
        }

        /// <summary>
        /// Initializes the size of the window.
        /// </summary>
        /// <param name="initialLoad">if set to <c>true</c> [initial load].</param>
        protected virtual void InitWindowSize(bool initialLoad = true)
        {
            var service = DIResolver.Get<IWindowStateService>();
            if (service.IsDefined() || service.IsMaximized())
            {
                oldPosition ??= Position;
                oldHeight ??= Height;
                oldWidth ??= Width;

                if (initialLoad)
                {
                    WindowState = WindowState.Normal;
                    if (oldPosition.HasValue)
                    {
                        Position = oldPosition.GetValueOrDefault();
                    }

                    if (oldHeight.HasValue)
                    {
                        Height = oldHeight.GetValueOrDefault();
                    }

                    if (oldWidth.HasValue)
                    {
                        Width = oldWidth.GetValueOrDefault();
                    }
                }

                static bool isValid(int value)
                {
                    return value > 0 && !double.IsInfinity(value) && !double.IsNaN(value);
                }

                try
                {
                    var state = service.Get();
                    if (isValid(state.Height.GetValueOrDefault()))
                    {
                        Height = state.Height.GetValueOrDefault();
                    }
                    else if (!isValid((int)Height))
                    {
                        Height = MinHeight + ExtendClientAreaTitleBarHeightHint > 0 ? ExtendClientAreaTitleBarHeightHint : 0;
                    }

                    if (isValid(state.Width.GetValueOrDefault()))
                    {
                        Width = state.Width.GetValueOrDefault();
                    }
                    else if (!isValid((int)Width))
                    {
                        Width = MinWidth;
                    }

                    // Silly setup code, isn't it?
                    var pos = Position.WithX(state.LocationX.GetValueOrDefault());
                    pos = pos.WithY(state.LocationY.GetValueOrDefault());
                    var activeScreen = Screens.ScreenFromPoint(pos) ?? Screens.Primary;
                    var totalScreenX = Screens.All.Sum(p => p.WorkingArea.Width);
                    var locX = state.LocationX.GetValueOrDefault() + state.Width.GetValueOrDefault() > totalScreenX ? totalScreenX - state.Width.GetValueOrDefault() : state.LocationX.GetValueOrDefault();
                    var locY = state.LocationY.GetValueOrDefault() + state.Height.GetValueOrDefault() > activeScreen.WorkingArea.Height
                        ? activeScreen.WorkingArea.Height - state.Height.GetValueOrDefault()
                        : state.LocationY.GetValueOrDefault();
                    if (isValid(locX) && isValid(locY))
                    {
                        pos = Position.WithX(locX);
                        pos = pos.WithY(locY);
                        Position = pos;
                    }

                    if (initialLoad)
                    {
                        WindowState = state.IsMaximized.GetValueOrDefault() ? WindowState.Maximized : WindowState.Normal;
                    }
                }
                catch (Exception ex)
                {
                    // Sometimes people change their monitor configuration or their system breaks down, so fix this
                    var log = DIResolver.Get<ILogger>();
                    log.Error(ex);
                    SizeToContent = SizeToContent.Manual;
                    WindowStartupLocation = WindowStartupLocation.CenterScreen;
                    WindowState = WindowState.Normal;
                    Position = oldPosition.GetValueOrDefault();
                    Height = oldHeight.GetValueOrDefault();
                    Width = oldWidth.GetValueOrDefault();
                }
            }
        }

        /// <summary>
        /// Kills the hotkeys.
        /// </summary>
        /// <param name="hotkeys">The hotkeys.</param>
        protected virtual void KillHotkeys(Dictionary<string, KeyGesture> hotkeys)
        {
            var enterBindings = KeyBindings.Where(p => hotkeys.ContainsValue(p.Gesture)).ToList();
            foreach (var item in enterBindings)
            {
                KeyBindings.Remove(item);
            }
        }

        /// <summary>
        /// Called when [activated].
        /// </summary>
        /// <param name="disposables">The disposables.</param>
        protected override void OnActivated(CompositeDisposable disposables)
        {
            MessageBus.Current.Listen<ShutdownStateEventArgs>()
                .Subscribe(x =>
                {
                    shutDownState ??= DIResolver.Get<IShutDownState>();
                    shutDownState.Toggle(!x.PreventShutdown);
                    preventShutdown = x.PreventShutdown;
                    if (shutdownRequested && !preventShutdown)
                    {
                        Dispatcher.UIThread.InvokeAsync(() => { ((IClassicDesktopStyleApplicationLifetime)Application.Current!.ApplicationLifetime!).Shutdown(); });
                    }
                }).DisposeWith(disposables);

            this.WhenAnyValue(v => v.ViewModel.RegisterHotkeyCommand).Subscribe(_ => { InitializeHotKeys(); }).DisposeWith(disposables);

            var hotkeySuspendHandler = DIResolver.Get<SuspendHotkeysHandler>();
            hotkeySuspendHandler.Subscribe(s =>
            {
                Dispatcher.UIThread.SafeInvoke(() =>
                {
                    if (s.SuspendHotkeys)
                    {
                        KillHotkeys(GetHotKeyGestures());
                    }
                    else
                    {
                        InitializeHotKeys();
                    }
                });
            }).DisposeWith(disposables);

            var allowEnterHotkeyHandler = DIResolver.Get<AllowEnterHotKeysHandler>();
            allowEnterHotkeyHandler.Subscribe(s =>
            {
                Dispatcher.UIThread.SafeInvoke(() =>
                {
                    if (!s.AllowEnter)
                    {
                        KillHotkeys(GetEnterKeyGestures());
                    }
                    else
                    {
                        InitializeEnterHotKeys();
                    }
                });
            }).DisposeWith(disposables);

            base.OnActivated(disposables);
        }

        /// <summary>
        /// Handles the <see cref="E:Closing" /> event.
        /// </summary>
        /// <param name="e">The <see cref="CancelEventArgs" /> instance containing the event data.</param>
        /// <remarks>A type that derives from <see cref="T:Avalonia.Controls.Window" />  may override <see cref="M:Avalonia.Controls.Window.OnClosing(System.ComponentModel.CancelEventArgs)" />. The
        /// overridden method must call <see cref="M:Avalonia.Controls.Window.OnClosing(System.ComponentModel.CancelEventArgs)" /> on the base class if the
        /// <see cref="E:Avalonia.Controls.Window.Closing" /> event needs to be raised.</remarks>
        protected override void OnClosing(CancelEventArgs e)
        {
            if (migrationCloseRequested)
            {
                try
                {
                    base.OnClosing(e);
                    if (e.Cancel || preventShutdown)
                    {
                        e.Cancel = true;
                        return;
                    }
                    if (!SaveWindowState())
                    {
                        migrationSaveFailure = new InvalidOperationException("The migration close window-state save was refused.");
                        e.Cancel = true;
                    }
                }
                catch (Exception ex)
                {
                    migrationSaveFailure = ex;
                    e.Cancel = true;
                }
                return;
            }

            if (preventShutdown)
            {
                e.Cancel = true;
                shutdownRequested = true;
                var locManager = DIResolver.Get<ILocalizationManager>();
                var message = locManager.GetResource(LocalizationResources.App.BackgroundOperationMessage);
                var id = DIResolver.Get<IIDGenerator>().GetNextId();
                ViewModel!.TriggerManualOverlay(id, true, message);
            }
            else
            {
                SaveWindowState();
            }

            base.OnClosing(e);
        }

        /// <summary>
        /// Called when [property changed].
        /// </summary>
        /// <typeparam name="T"></typeparam>
        /// <param name="change">The change.</param>
        protected override void OnPropertyChanged<T>(AvaloniaPropertyChangedEventArgs<T> change)
        {
            base.OnPropertyChanged(change);
            if (change != null && change.Property == WindowStateProperty)
            {
                if (change.OldValue.HasValue && change.OldValue.GetValueOrDefault(WindowState) == WindowState.Maximized)
                {
                    InitWindowSize(false);
                }

                if (WindowState != WindowState.Minimized)
                {
                    ActualState = WindowState;
                }
            }
        }

        /// <summary>
        /// Initializes the component.
        /// </summary>
        private void InitializeComponent()
        {
            AvaloniaXamlLoader.Load(this);

            if (!Design.IsDesignMode)
            {
                Opened += async (_, _) =>
                {
                    await Dispatcher.UIThread.InvokeAsync(InitializeWindowState, DispatcherPriority.Loaded);
                };
            }

            InitializeWindowState();
        }

        /// <summary>
        /// Initializes the state of the window.
        /// </summary>
        private void InitializeWindowState()
        {
            if (!Design.IsDesignMode)
            {
                InitWindowSize();
            }

            ActualState = WindowState != WindowState.Minimized ? WindowState : WindowState.Normal;
        }

        /// <summary>
        /// Saves the state of the window.
        /// </summary>
        private bool SaveWindowState()
        {
            var service = DIResolver.Get<IWindowStateService>();
            var state = service.Get();
            if (WindowState == WindowState.Maximized)
            {
                state.IsMaximized = true;
            }
            else
            {
                var totalScreenX = Screens.All.Sum(p => p.WorkingArea.Width);
                var totalScreenY = Screens.All.Max(p => p.WorkingArea.Height);
                var locX = Position.X + ClientSize.Width > totalScreenX ? totalScreenX - ClientSize.Width : Position.X;
                var locY = Position.Y + ClientSize.Height > totalScreenY ? totalScreenY - ClientSize.Height : Position.Y;
                if (locX < 0.0)
                {
                    locX = 0;
                }

                if (locY < 0.0)
                {
                    locY = 0;
                }

                state.Height = Convert.ToInt32(ClientSize.Height) - Convert.ToInt32(ExtendClientAreaTitleBarHeightHint > 0 ? ExtendClientAreaTitleBarHeightHint : 0);
                state.Width = Convert.ToInt32(ClientSize.Width);
                state.IsMaximized = false;
                state.LocationX = Convert.ToInt32(locX);
                state.LocationY = Convert.ToInt32(locY);
            }

            return service.Save(state);
        }

        #endregion Methods
    }
}
