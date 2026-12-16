// ***********************************************************************
// Assembly         : IronyModManager
// Author           : Mario
// Created          : 03-03-2020
//
// Last Modified By : Mario
// Last Modified On : 09-20-2026
// ***********************************************************************
// <copyright file="CollectionModsControlViewModel.cs" company="Mario">
//     Mario
// </copyright>
// <summary></summary>
// ***********************************************************************

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Reactive;
using System.Reactive.Disposables;
using System.Reactive.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using DynamicData;
using IronyModManager.Common;
using IronyModManager.Common.Events;
using IronyModManager.Common.ViewModels;
using IronyModManager.DI;
using IronyModManager.Implementation;
using IronyModManager.Implementation.Actions;
using IronyModManager.Implementation.Hotkey;
using IronyModManager.Implementation.MessageBus.Events;
using IronyModManager.Localization.Attributes;
using IronyModManager.Models.Common;
using IronyModManager.Services.Common;
using IronyModManager.Shared;
using Nito.AsyncEx;
using ReactiveUI;
using static IronyModManager.ViewModels.Controls.ModifyCollectionControlViewModel;

namespace IronyModManager.ViewModels.Controls
{
    /// <summary>
    /// Class CollectionModsControlViewModel.
    /// Implements the <see cref="IronyModManager.Common.ViewModels.BaseViewModel" />
    /// </summary>
    /// <seealso cref="IronyModManager.Common.ViewModels.BaseViewModel" />
    [ExcludeFromCoverage("This should be tested via functional testing.")]
    public class CollectionModsControlViewModel : BaseViewModel
    {
        #region Fields

        /// <summary>
        /// The clipboard separator
        /// </summary>
        private const string ClipboardSeparator = " || ";

        /// <summary>
        /// Owns persisted collection membership policy independently from effective mod enablement.
        /// </summary>
        private readonly CollectionModMembership collectionModMembership;

        /// <summary>
        /// Coordinates activation-scoped event subscriptions.
        /// </summary>
        private readonly CollectionModsEventCoordinator eventCoordinator;

        /// <summary>
        /// The game service
        /// </summary>
        private readonly IGameService gameService;

        /// <summary>
        /// Owns common mod-control user interactions.
        /// </summary>
        private readonly CollectionModsInteraction interaction;

        /// <summary>
        /// The mod collection service
        /// </summary>
        private readonly IModCollectionService modCollectionService;

        /// <summary>
        /// The mod patch collection service
        /// </summary>
        private readonly IModPatchCollectionService modPatchCollectionService;

        /// <summary>
        /// Coordinates authoritative collection resolution and virtual-mod warning policy.
        /// </summary>
        private readonly CollectionModReconciliationCoordinator modReconciliationCoordinator;

        /// <summary>
        /// The mod service
        /// </summary>
        private readonly IModService modService;

        /// <summary>
        /// Coordinates collection operation progress subscriptions and presentation.
        /// </summary>
        private readonly CollectionOperationProgressCoordinator operationProgressCoordinator;

        /// <summary>
        /// Coordinates collection-list presentation controls and persisted UI state.
        /// </summary>
        private readonly CollectionModsPresentationCoordinator presentationCoordinator;

        /// <summary>
        /// The redo stack
        /// </summary>
        private readonly Stack<CollectionMembershipHistorySnapshot> redoStack = new();

        /// <summary>
        /// The reorder lock
        /// </summary>
        private readonly AsyncLock reorderLock = new();

        /// <summary>
        /// The reorder queue
        /// </summary>
        private readonly ConcurrentBag<IMod> reorderQueue;

        /// <summary>
        /// The report export service
        /// </summary>
        private readonly IReportExportService reportExportService;

        /// <summary>
        /// The undo stack
        /// </summary>
        private readonly Stack<CollectionMembershipHistorySnapshot> undoStack = new();

        /// <summary>
        /// The active game
        /// </summary>
        private IGame activeGame;

        private readonly Dictionary<string, (IModCollection Collection, IList<IMod> Mods, IMod SelectedMod)> gamePresentations = new();
        private (string Game, string Collection) savedSelectionContext;
        private bool presentingGameContext;
        private bool awaitingAuthoritativeMods = true;

        /// <summary>
        // ReSharper disable once GrammarMistakeInComment
        /// The enable all toggled state flag
        /// </summary>
        private bool enableAllToggledState;

        /// <summary>
        /// The mod order changed
        /// </summary>
        private IDisposable modOrderChanged;

        /// <summary>
        /// The mod selected changed
        /// </summary>
        private IDisposable modSelectedChanged;

        /// <summary>
        /// The refresh in progress
        /// </summary>
        private bool refreshInProgress;

        /// <summary>
        /// The reorder token
        /// </summary>
        private CancellationTokenSource reorderToken;

        /// <summary>
        /// The restore collection selection
        /// </summary>
        private string restoreCollectionSelection = string.Empty;

        /// <summary>
        /// The skip mod collection save
        /// </summary>
        private bool skipModCollectionSave;

        /// <summary>
        /// The skip mod selection save
        /// </summary>
        private bool skipModSelectionSave;

        /// <summary>
        /// The skip reorder
        /// </summary>
        private bool skipReorder;

        #endregion Fields

        #region Constructors

        /// <summary>
        /// Initializes a new instance of the <see cref="CollectionModsControlViewModel" /> class.
        /// </summary>
        /// <param name="reportExportService">The report export service.</param>
        /// <param name="patchMod">The patch mod.</param>
        /// <param name="hashReportView">The hash report view.</param>
        /// <param name="modCollectionService">The mod collection service.</param>
        /// <param name="modPatchCollectionService">The mod patch collection service.</param>
        /// <param name="modService">The mod service.</param>
        /// <param name="gameService">The game service.</param>
        /// <param name="addNewCollection">The add new collection.</param>
        /// <param name="exportCollection">The export collection.</param>
        /// <param name="modifyCollection">The modify collection.</param>
        /// <param name="interaction">The mod-control user interaction facade.</param>
        /// <param name="coordinatorFactory">The Collection Mods collaborator factory.</param>
        public CollectionModsControlViewModel(IReportExportService reportExportService, PatchModControlViewModel patchMod,
            HashReportControlViewModel hashReportView, IModCollectionService modCollectionService,
            IModPatchCollectionService modPatchCollectionService, IModService modService, IGameService gameService,
            AddNewCollectionControlViewModel addNewCollection, ExportModCollectionControlViewModel exportCollection, ModifyCollectionControlViewModel modifyCollection,
            CollectionModsInteraction interaction, ICollectionModsCoordinatorFactory coordinatorFactory)
        {
            var coordinators = coordinatorFactory.Create();
            this.reportExportService = reportExportService;
            PatchMod = patchMod;
            this.interaction = interaction;
            this.modCollectionService = modCollectionService;
            AddNewCollection = addNewCollection;
            ExportCollection = exportCollection;
            SearchMods = coordinators.Presentation.SearchMods;
            ModNameSortOrder = coordinators.Presentation.ModNameSortOrder;
            ModifyCollection = modifyCollection;
            this.modService = modService;
            this.gameService = gameService;
            modReconciliationCoordinator = coordinators.Reconciliation;
            collectionModMembership = coordinators.Membership;
            operationProgressCoordinator = coordinators.Operations;
            presentationCoordinator = coordinators.Presentation;
            eventCoordinator = coordinators.Events;
            this.modPatchCollectionService = modPatchCollectionService;
            HashReportView = hashReportView;
            SearchMods.ShowArrows = true;
            reorderQueue = [];
        }

        #endregion Constructors

        #region Delegates

        /// <summary>
        /// Delegate ConflictSolverStateChangedDelegate
        /// </summary>
        /// <param name="collectionName">Name of the collection.</param>
        /// <param name="isValid">if set to <c>true</c> [is valid].</param>
        public delegate void ConflictSolverStateChangedDelegate(string collectionName, bool isValid);

        /// <summary>
        /// Delegate ModReorderedDelegate
        /// </summary>
        /// <param name="mod">The mod.</param>
        /// <param name="instant">if set to <c>true</c> [instant].</param>
        public delegate void ModReorderedDelegate(IMod mod, bool instant);

        #endregion Delegates

        #region Events

        /// <summary>
        /// Occurs when [after undo redo].
        /// </summary>
        public event EventHandler AfterUndoRedo;

        /// <summary>
        /// Occurs when [before undo redo].
        /// </summary>
        public event EventHandler BeforeUndoRedo;

        /// <summary>
        /// Occurs when [conflict solver state changed].
        /// </summary>
        public event ConflictSolverStateChangedDelegate ConflictSolverStateChanged;

        /// <summary>
        /// Occurs when [mod reordered].
        /// </summary>
        public event ModReorderedDelegate ModReordered;

        #endregion Events

        #region Enums

        /// <summary>
        /// Enum ImportActionType
        /// </summary>
        public enum ImportActionType
        {
            /// <summary>
            /// The import
            /// </summary>
            Import,

            /// <summary>
            /// The export
            /// </summary>
            Export
        }

        /// <summary>
        /// Enum ImportProviderType
        /// </summary>
        public enum ImportProviderType
        {
            /// <summary>
            /// The default
            /// </summary>
            Default,

            /// <summary>
            /// The default order only
            /// </summary>
            DefaultOrderOnly,

            /// <summary>
            /// The default with all mods
            /// </summary>
            DefaultWithAllMods,

            /// <summary>
            /// The paradoxos
            /// </summary>
            Paradoxos,

            /// <summary>
            /// The paradox
            /// </summary>
            Paradox,

            /// <summary>
            /// The paradox launcher
            /// </summary>
            ParadoxLauncher,

            /// <summary>
            /// The paradox launcher beta
            /// </summary>
            ParadoxLauncherBeta,

            /// <summary>
            /// The paradox launcher json
            /// </summary>
            ParadoxLauncherJson,

            /// <summary>
            /// The paradox launcher json202110
            /// </summary>
            ParadoxLauncherJson202110
        }

        #endregion Enums

        #region Properties

        /// <summary>
        /// Gets or sets the achievement compatible.
        /// </summary>
        /// <value>The achievement compatible.</value>
        [StaticLocalization(LocalizationResources.Achievements.AchievementCompatible)]
        public virtual string AchievementCompatible { get; protected set; }

        /// <summary>
        /// Gets or sets the add new collection.
        /// </summary>
        /// <value>The add new collection.</value>
        public virtual AddNewCollectionControlViewModel AddNewCollection { get; protected set; }

        /// <summary>
        /// Gets or sets a value indicating whether [all mods enabled].
        /// </summary>
        /// <value><c>true</c> if [all mods enabled]; otherwise, <c>false</c>.</value>
        public virtual bool AllModsEnabled { get; protected set; }

        /// <summary>
        /// Gets or sets a value indicating whether [allow mod selection].
        /// </summary>
        /// <value><c>true</c> if [allow mod selection]; otherwise, <c>false</c>.</value>
        public virtual bool AllowModSelection { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether [collection jump on position change].
        /// </summary>
        /// <value><c>true</c> if [collection jump on position change]; otherwise, <c>false</c>.</value>
        public virtual bool CollectionJumpOnPositionChange { get; protected set; }

        /// <summary>
        /// Gets or sets the collection jump on position change command.
        /// </summary>
        /// <value>The collection jump on position change command.</value>
        public virtual ReactiveCommand<Unit, Unit> CollectionJumpOnPositionChangeCommand { get; protected set; }

        /// <summary>
        /// Gets or sets the collection jump on position change label.
        /// </summary>
        /// <value>The collection jump on position change label.</value>
        public virtual string CollectionJumpOnPositionChangeLabel { get; protected set; }

        /// <summary>
        /// Gets or sets the context menu mod.
        /// </summary>
        /// <value>The context menu mod.</value>
        public virtual IMod ContextMenuMod { get; set; }

        /// <summary>
        /// Gets or sets a value representing the copy mod path.
        /// </summary>
        /// <value>The copy mod path.</value>
        [StaticLocalization(LocalizationResources.Mod_App_Actions.CopyPath)]
        public virtual string CopyModPath { get; protected set; }

        /// <summary>
        /// Gets or sets a value representing the copy mod path command.<see cref="ReactiveUI.ReactiveCommand{System.Reactive.Unit, System.Reactive.Unit}" />
        /// </summary>
        /// <value>The copy mod path command.</value>
        public virtual ReactiveCommand<Unit, Unit> CopyModPathCommand { get; protected set; }

        /// <summary>
        /// Gets or sets the copy URL.
        /// </summary>
        /// <value>The copy URL.</value>
        [StaticLocalization(LocalizationResources.Mod_App_Actions.Copy)]
        public virtual string CopyUrl { get; protected set; }

        /// <summary>
        /// Gets or sets the copy URL command.
        /// </summary>
        /// <value>The copy URL command.</value>
        public virtual ReactiveCommand<Unit, Unit> CopyUrlCommand { get; protected set; }

        /// <summary>
        /// Gets or sets the create.
        /// </summary>
        /// <value>The create.</value>
        [StaticLocalization(LocalizationResources.Collection_Mods.Create)]
        public virtual string Create { get; protected set; }

        /// <summary>
        /// Gets or sets the create class.
        /// </summary>
        /// <value>The create class.</value>
        public virtual string CreateClass { get; protected set; }

        /// <summary>
        /// Gets or sets the create command.
        /// </summary>
        /// <value>The create command.</value>
        public virtual ReactiveCommand<Unit, Unit> CreateCommand { get; protected set; }

        /// <summary>
        /// Gets or sets the enable all command.
        /// </summary>
        /// <value>The enable all command.</value>
        public virtual ReactiveCommand<Unit, Unit> EnableAllCommand { get; protected set; }

        /// <summary>
        /// Gets or sets a value indicating whether [entering new collection].
        /// </summary>
        /// <value><c>true</c> if [entering new collection]; otherwise, <c>false</c>.</value>
        public virtual bool EnteringNewCollection { get; protected set; }

        /// <summary>
        /// Gets or sets the export collection.
        /// </summary>
        /// <value>The export collection.</value>
        public virtual ExportModCollectionControlViewModel ExportCollection { get; protected set; }

        /// <summary>
        /// Gets or sets the export collection report.
        /// </summary>
        /// <value>The export collection report.</value>
        [StaticLocalization(LocalizationResources.Collection_Mods.FileHash.ExportCollection)]
        public virtual string ExportCollectionReport { get; protected set; }

        /// <summary>
        /// Gets or sets the export collection report command.
        /// </summary>
        /// <value>The export collection report command.</value>
        public virtual ReactiveCommand<Unit, Unit> ExportCollectionReportCommand { get; protected set; }

        /// <summary>
        /// Gets or sets the export collection to clipboard.
        /// </summary>
        /// <value>The export collection to clipboard.</value>
        [StaticLocalization(LocalizationResources.Collection_Mods.ExportToClipboard)]
        public virtual string ExportCollectionToClipboard { get; protected set; }

        /// <summary>
        /// Gets or sets the export collection to clipboard command.
        /// </summary>
        /// <value>The export collection to clipboard command.</value>
        public virtual ReactiveCommand<Unit, Unit> ExportCollectionToClipboardCommand { get; protected set; }

        /// <summary>
        /// Gets or sets the export collection to clipboard full.
        /// </summary>
        /// <value>The export collection to clipboard full.</value>
        [StaticLocalization(LocalizationResources.Collection_Mods.ExportToClipboardFull)]
        public virtual string ExportCollectionToClipboardFull { get; protected set; }

        /// <summary>
        /// Gets or sets the export collection to clipboard full command.
        /// </summary>
        /// <value>The export collection to clipboard full command.</value>
        public virtual ReactiveCommand<Unit, Unit> ExportCollectionToClipboardFullCommand { get; protected set; }

        /// <summary>
        /// Gets or sets the export game report.
        /// </summary>
        /// <value>The export game report.</value>
        [StaticLocalization(LocalizationResources.Collection_Mods.FileHash.ExportGame)]
        public virtual string ExportGameReport { get; protected set; }

        /// <summary>
        /// Gets or sets the export game report command.
        /// </summary>
        /// <value>The export game report command.</value>
        public virtual ReactiveCommand<Unit, Unit> ExportGameReportCommand { get; protected set; }

        /// <summary>
        /// Gets or sets the hash report view.
        /// </summary>
        /// <value>The hash report view.</value>
        public virtual HashReportControlViewModel HashReportView { get; protected set; }

        /// <summary>
        /// Gets or sets the hovered mod.
        /// </summary>
        /// <value>The hovered mod.</value>
        public virtual IMod HoveredMod { get; set; }

        /// <summary>
        /// Gets or sets the import collection from clipboard.
        /// </summary>
        /// <value>The import collection from clipboard.</value>
        [StaticLocalization(LocalizationResources.Collection_Mods.ImportFromClipboard.Title)]
        public virtual string ImportCollectionFromClipboard { get; protected set; }

        /// <summary>
        /// Gets or sets the import collection from clipboard command.
        /// </summary>
        /// <value>The import collection from clipboard command.</value>
        public virtual ReactiveCommand<Unit, Unit> ImportCollectionFromClipboardCommand { get; protected set; }

        /// <summary>
        /// Gets or sets the import report.
        /// </summary>
        /// <value>The import report.</value>
        [StaticLocalization(LocalizationResources.Collection_Mods.FileHash.Import)]
        public virtual string ImportReport { get; protected set; }

        /// <summary>
        /// Gets or sets the import report command.
        /// </summary>
        /// <value>The import report command.</value>
        public virtual ReactiveCommand<Unit, Unit> ImportReportCommand { get; protected set; }

        /// <summary>
        /// Gets or sets the local mod tooltip.
        /// </summary>
        /// <value>The local mod tooltip.</value>
        [StaticLocalization(LocalizationResources.ModSource.Local)]
        public virtual string LocalModTooltip { get; protected set; }

        /// <summary>
        /// Gets or sets the maximum order.
        /// </summary>
        /// <value>The maximum order.</value>
        public virtual int MaxOrder { get; protected set; }

        /// <summary>
        /// Gets or sets the mod collections.
        /// </summary>
        /// <value>The mod collections.</value>
        public virtual IEnumerable<IModCollection> ModCollections { get; protected set; }

        /// <summary>
        /// Gets or sets the modify collection.
        /// </summary>
        /// <value>The modify collection.</value>
        public virtual ModifyCollectionControlViewModel ModifyCollection { get; protected set; }

        /// <summary>
        /// Gets or sets the name of the mod.
        /// </summary>
        /// <value>The name of the mod.</value>
        [StaticLocalization(LocalizationResources.Collection_Mods.Mod_Name)]
        public virtual string ModName { get; protected set; }

        /// <summary>
        /// Gets or sets the mod name sort order.
        /// </summary>
        /// <value>The mod name sort order.</value>
        public virtual SortOrderControlViewModel ModNameSortOrder { get; protected set; }

        /// <summary>
        /// Gets or sets the mod order.
        /// </summary>
        /// <value>The mod order.</value>
        [StaticLocalization(LocalizationResources.Collection_Mods.Order)]
        public virtual string ModOrder { get; protected set; }

        /// <summary>
        /// Gets or sets the mods.
        /// </summary>
        /// <value>The mods.</value>
        public virtual IEnumerable<IMod> Mods { get; protected set; }

        /// <summary>
        /// Gets or sets the mod selected.
        /// </summary>
        /// <value>The mod selected.</value>
        [StaticLocalization(LocalizationResources.Collection_Mods.Selected)]
        public virtual string ModSelected { get; protected set; }

        /// <summary>
        /// Gets or sets a value indicating whether [needs mod list refresh].
        /// </summary>
        /// <value><c>true</c> if [needs mod list refresh]; otherwise, <c>false</c>.</value>
        public virtual bool NeedsModListRefresh { get; protected set; }

        /// <summary>
        /// Gets or sets the not achievement compatible.
        /// </summary>
        /// <value>The not achievement compatible.</value>
        [StaticLocalization(LocalizationResources.Achievements.NotAchievementCompatible)]
        public virtual string NotAchievementCompatible { get; protected set; }

        /// <summary>
        /// Gets or sets the open in associated application.
        /// </summary>
        /// <value>The open in associated application.</value>
        [StaticLocalization(LocalizationResources.Mod_App_Actions.OpenInAssociatedApp)]
        public virtual string OpenInAssociatedApp { get; protected set; }

        /// <summary>
        /// Gets or sets the open in associated application command.
        /// </summary>
        /// <value>The open in associated application command.</value>
        public virtual ReactiveCommand<Unit, Unit> OpenInAssociatedAppCommand { get; protected set; }

        /// <summary>
        /// Gets or sets the open in steam.
        /// </summary>
        /// <value>The open in steam.</value>
        [StaticLocalization(LocalizationResources.Mod_App_Actions.OpenInSteam)]
        public virtual string OpenInSteam { get; protected set; }

        /// <summary>
        /// Gets or sets the open in steam command.
        /// </summary>
        /// <value>The open in steam command.</value>
        public virtual ReactiveCommand<Unit, Unit> OpenInSteamCommand { get; protected set; }

        /// <summary>
        /// Gets or sets the open URL.
        /// </summary>
        /// <value>The open URL.</value>
        [StaticLocalization(LocalizationResources.Mod_App_Actions.Open)]
        public virtual string OpenUrl { get; protected set; }

        /// <summary>
        /// Gets or sets the open URL command.
        /// </summary>
        /// <value>The open URL command.</value>
        public virtual ReactiveCommand<Unit, Unit> OpenUrlCommand { get; protected set; }

        /// <summary>
        /// Gets or sets the paradox mod tooltip.
        /// </summary>
        /// <value>The paradox mod tooltip.</value>
        [StaticLocalization(LocalizationResources.ModSource.Paradox)]
        public virtual string ParadoxModTooltip { get; protected set; }

        /// <summary>
        /// Gets or sets the patch mod.
        /// </summary>
        /// <value>The patch mod.</value>
        public virtual PatchModControlViewModel PatchMod { get; protected set; }

        /// <summary>
        /// Gets or sets the redo.
        /// </summary>
        /// <value>The redo.</value>
        [StaticLocalization(LocalizationResources.Collection_Mods.Redo)]
        public virtual string Redo { get; protected set; }

        /// <summary>
        /// Gets or sets the redo command.
        /// </summary>
        /// <value>The redo command.</value>
        public virtual ReactiveCommand<Unit, Unit> RedoCommand { get; protected set; }

        /// <summary>
        /// Gets or sets the remove.
        /// </summary>
        /// <value>The remove.</value>
        [StaticLocalization(LocalizationResources.Collection_Mods.Remove)]
        public virtual string Remove { get; protected set; }

        /// <summary>
        /// Gets or sets the remove command.
        /// </summary>
        /// <value>The remove command.</value>
        public virtual ReactiveCommand<Unit, Unit> RemoveCommand { get; protected set; }

        /// <summary>
        /// Gets the explicit action for removing a virtual placeholder from the collection.
        /// </summary>
        /// <value>The remove from collection.</value>
        [StaticLocalization(LocalizationResources.Collection_Mods.RemoveFromCollection)]
        public virtual string RemoveFromCollection { get; protected set; }

        /// <summary>
        /// Gets the explicit action for removing a virtual placeholder from the collection.
        /// </summary>
        /// <value>The remove from collection command.</value>
        public virtual ReactiveCommand<Unit, Unit> RemoveFromCollectionCommand { get; protected set; }

        /// <summary>
        /// Gets or sets the search mods.
        /// </summary>
        /// <value>The search mods.</value>
        public virtual SearchModsControlViewModel SearchMods { get; protected set; }

        /// <summary>
        /// Gets or sets the search mods col span.
        /// </summary>
        /// <value>The search mods col span.</value>
        public virtual int SearchModsColSpan { get; protected set; }

        /// <summary>
        /// Gets or sets the search mods watermark.
        /// </summary>
        /// <value>The search mods watermark.</value>
        [StaticLocalization(LocalizationResources.Collection_Mods.Filter)]
        public virtual string SearchModsWatermark { get; protected set; }

        /// <summary>
        /// Gets or sets the selected mod.
        /// </summary>
        /// <value>The selected mod.</value>
        public virtual IMod SelectedMod { get; protected set; }

        /// <summary>
        /// Gets or sets the selected mod collection.
        /// </summary>
        /// <value>The selected mod collection.</value>
        public virtual IModCollection SelectedModCollection { get; protected set; }

        /// <summary>
        /// Gets or sets the selected mods.
        /// </summary>
        /// <value>The selected mods.</value>
        public virtual IList<IMod> SelectedMods { get; protected set; }

        /// <summary>
        /// Gets or sets a value indicating whether [show advanced features].
        /// </summary>
        /// <value><c>true</c> if [show advanced features]; otherwise, <c>false</c>.</value>
        public virtual bool ShowAdvancedFeatures { get; protected set; }

        /// <summary>
        /// Gets or sets the steam mod tooltip.
        /// </summary>
        /// <value>The steam mod tooltip.</value>
        [StaticLocalization(LocalizationResources.ModSource.Steam)]
        public virtual string SteamModTooltip { get; protected set; }

        /// <summary>
        /// Gets or sets the title.
        /// </summary>
        /// <value>The title.</value>
        [StaticLocalization(LocalizationResources.Collection_Mods.Name)]
        public virtual string Title { get; protected set; }

        /// <summary>
        /// Gets or sets the undo.
        /// </summary>
        /// <value>The undo.</value>
        [StaticLocalization(LocalizationResources.Collection_Mods.Undo)]
        public virtual string Undo { get; protected set; }

        /// <summary>
        /// Gets or sets the undo command.
        /// </summary>
        /// <value>The undo command.</value>
        public virtual ReactiveCommand<Unit, Unit> UndoCommand { get; protected set; }

        #endregion Properties

        #region Methods

        /// <summary>
        /// Determines whether this instance [can export game].
        /// </summary>
        /// <returns>bool.</returns>
        public virtual bool CanExportGame()
        {
            return activeGame != null && !string.IsNullOrWhiteSpace(activeGame.ExecutableLocation) && System.IO.File.Exists(activeGame.ExecutableLocation);
        }

        /// <summary>
        /// Determines whether this instance [can export mods].
        /// </summary>
        /// <returns><c>true</c> if this instance [can export mods]; otherwise, <c>false</c>.</returns>
        public virtual bool CanExportMods()
        {
            return activeGame != null && SelectedMods?.Any(p => !p.IsVirtual) == true;
        }

        /// <summary>
        /// Gets the effective collection members that can participate in a Conflict Solver session.
        /// </summary>
        /// <returns>The ordered, file-backed mod instances available for analysis.</returns>
        public virtual IReadOnlyList<IMod> GetConflictSolverMods()
        {
            return SelectedMods?.Where(p => !p.IsVirtual).ToList() ?? [];
        }

        /// <summary>
        /// Gets the context menu mod steam URL.
        /// </summary>
        /// <returns>System.String.</returns>
        public virtual string GetContextMenuModSteamUrl()
        {
            if (ContextMenuMod != null)
            {
                var url = modService.BuildSteamUrl(ContextMenuMod);
                return url;
            }

            return string.Empty;
        }

        /// <summary>
        /// Gets the context menu mod URL.
        /// </summary>
        /// <returns>System.String.</returns>
        public virtual string GetContextMenuModUrl()
        {
            if (ContextMenuMod != null)
            {
                var url = modService.BuildModUrl(ContextMenuMod);
                return url;
            }

            return string.Empty;
        }

        /// <summary>
        /// Handles enable all toggled.
        /// </summary>
        /// <param name="toggledState">if set to <c>true</c> [toggled state].</param>
        /// <param name="enabled">if set to <c>true</c> [enabled].</param>
        /// <param name="enabledMods">The enabled mods.</param>
        public virtual void HandleEnableAllToggled(bool toggledState, bool enabled, IEnumerable<IMod> enabledMods)
        {
            switch (toggledState)
            {
                case true:
                    skipModCollectionSave = true;
                    break;
                case false when enableAllToggledState:
                {
                    skipModCollectionSave = false;

                    var mods = new List<IMod>(SelectedMods);
                    if (enabledMods != null)
                    {
                        foreach (var item in enabledMods)
                        {
                            if (enabled)
                            {
                                if (!mods.Any(mod => modService.AreModIdentitiesEquivalent(mod, item)))
                                {
                                    mods.Add(item);
                                }
                            }
                            else
                            {
                                mods.RemoveAll(mod => modService.AreModIdentitiesEquivalent(mod, item));
                            }
                        }
                    }

                    SetSelectedModsState(mods.ToObservableCollection());

                    AllModsEnabled = AreAllRealModsEnabled();
                    InitSortersAndFilters();
                    SaveSelectedCollection();
                    RecognizeSortOrder(SelectedModCollection);
                    break;
                }
            }

            enableAllToggledState = toggledState;
        }

        /// <summary>
        /// Handles the mod refresh.
        /// </summary>
        /// <param name="isRefreshing">if set to <c>true</c> [is refreshing].</param>
        /// <param name="mods">The mods.</param>
        /// <param name="activeGame">The active game.</param>
        public virtual void HandleModRefresh(bool isRefreshing, IEnumerable<IMod> mods, IGame activeGame)
        {
            if (!modReconciliationCoordinator.CanReconcile(activeGame))
            {
                return;
            }

            switch (isRefreshing)
            {
                case true:
                    refreshInProgress = true;
                    break;
                case false:
                    SetMods(mods ?? [], activeGame);
                    refreshInProgress = false;
                    break;
            }
        }

        /// <summary>
        /// Instants the reorder selected items.
        /// </summary>
        /// <param name="mod">The mod.</param>
        /// <param name="newOrder">The new order.</param>
        public virtual void InstantReorderSelectedItems(IMod mod, int newOrder)
        {
            async Task reorder()
            {
                if (reorderToken != null)
                {
                    await reorderToken.CancelAsync();
                }

                reorderToken = new CancellationTokenSource();
                mod.Order = newOrder;
                if (!reorderQueue.Contains(mod))
                {
                    reorderQueue.Add(mod);
                }

                await PerformModReorderAsync(true, reorderToken.Token);
            }

            reorder().ConfigureAwait(false);
        }

        /// <summary>
        /// Determines whether [is redo available].
        /// </summary>
        /// <returns><c>true</c> if [is redo available]; otherwise, <c>false</c>.</returns>
        public virtual bool IsRedoAvailable()
        {
            return redoStack.Count != 0;
        }

        /// <summary>
        /// Determines whether [is undo available].
        /// </summary>
        /// <returns><c>true</c> if [is undo available]; otherwise, <c>false</c>.</returns>
        public virtual bool IsUndoAvailable()
        {
            return undoStack.Count != 0;
        }

        /// <summary>
        /// Called when [locale changed].
        /// </summary>
        /// <param name="newLocale">The new locale.</param>
        /// <param name="oldLocale">The old locale.</param>
        public override void OnLocaleChanged(string newLocale, string oldLocale)
        {
            SetAutoFocusLabel();
            presentationCoordinator.UpdateLocalization(SearchModsWatermark, ModName);
            base.OnLocaleChanged(newLocale, oldLocale);
        }

        /// <summary>
        /// Reloads the mod collection.
        /// </summary>
        public virtual void ReloadModCollection()
        {
            LoadModCollections();
        }

        /// <summary>
        /// Changes presentation ownership without resolving unknown absence or writing collection state.
        /// </summary>
        public virtual void PresentGameContext(IGame game, IEnumerable<IMod> mods)
        {
            awaitingAuthoritativeMods = true;
            if (activeGame?.Type == game?.Type && activeGame != null && SelectedModCollection != null)
            {
                gamePresentations[activeGame.Type] = (SelectedModCollection, SelectedMods?.ToList() ?? [], SelectedMod);
            }

            if (activeGame?.Type != game?.Type)
            {
                if (activeGame != null && SelectedModCollection != null)
                {
                    gamePresentations[activeGame.Type] = (SelectedModCollection, SelectedMods?.ToList() ?? [], SelectedMod);
                }

                modReconciliationCoordinator.Reset();
                undoStack.Clear();
                redoStack.Clear();
                reorderToken?.Cancel();
                reorderQueue.Clear();
                restoreCollectionSelection = string.Empty;
            }

            presentingGameContext = skipModCollectionSave = skipModSelectionSave = true;
            try
            {
                modSelectedChanged?.Dispose();
                modSelectedChanged = null;
                modOrderChanged?.Dispose();
                modOrderChanged = null;
                activeGame = game;
                Mods = mods ?? [];
                SelectedMod = ContextMenuMod = null;
                gamePresentations.TryGetValue(game?.Type ?? string.Empty, out var snapshot);
                ModCollections = modCollectionService.GetAll();
                SelectedModCollection = ModCollections?.FirstOrDefault(p => p.IsSelected);
                SelectedMods = snapshot.Collection?.Name == SelectedModCollection?.Name
                    ? snapshot.Mods ?? [] : [];
                SelectedMod = snapshot.SelectedMod == null ? null : SelectedMods.FirstOrDefault(p =>
                    modService.AreModIdentitiesEquivalent(p, snapshot.SelectedMod));
                ModifyCollection.ActiveCollection = SelectedModCollection;
                ModifyCollection.SelectedMods = SelectedMods;
                ExportCollection.CollectionName = SelectedModCollection?.Name;
                AllModsEnabled = false;
                MaxOrder = Math.Max(1, SelectedMods.Count);
            }
            finally
            {
                presentingGameContext = skipModCollectionSave = skipModSelectionSave = false;
            }
        }

        /// <summary>
        /// Resets this instance.
        /// </summary>
        /// <param name="fullReset">The full reset.</param>
        public virtual void Reset(bool fullReset = false)
        {
            if (fullReset)
            {
                modReconciliationCoordinator.Reset();
            }

            PatchMod.SetParameters(SelectedModCollection);
            HandleCollectionPatchStateAsync(SelectedModCollection?.Name).ConfigureAwait(false);
        }

        /// <summary>
        /// Sets or clears the local display-name override for the context-menu mod.
        /// This deliberately does not alter collection membership or undo/redo state.
        /// </summary>
        /// <param name="nameOverride">The requested alias, or null/whitespace to clear it.</param>
        /// <returns><c>true</c> when the mod has a stable alias identity.</returns>
        public virtual bool SetContextMenuModAlias(string nameOverride)
        {
            if (ContextMenuMod == null || !modService.SetModAlias(ContextMenuMod, nameOverride))
            {
                return false;
            }

            foreach (var mod in Mods?.Where(p => p.Game.Equals(ContextMenuMod.Game, StringComparison.OrdinalIgnoreCase) &&
                                                 p.DescriptorFile.Equals(ContextMenuMod.DescriptorFile, StringComparison.OrdinalIgnoreCase)) ?? [])
            {
                mod.NameOverride = ContextMenuMod.NameOverride;
            }

            return true;
        }

        /// <summary>
        /// Sets the mods.
        /// </summary>
        /// <param name="mods">The mods.</param>
        /// <param name="activeGame">The active game.</param>
        /// <param name="revalidationLock">The revalidation lock.</param>
        public virtual void SetMods(IEnumerable<IMod> mods, IGame activeGame,
            GameStateLockInfo revalidationLock = null)
        {
            if (!modReconciliationCoordinator.CanReconcile(activeGame, revalidationLock))
            {
                return;
            }

            awaitingAuthoritativeMods = false;
            var oldActiveGameType = this.activeGame?.Type ?? string.Empty;
            var currentActiveGameType = activeGame?.Type ?? string.Empty;
            this.activeGame = activeGame;
            Mods = mods;

            skipModCollectionSave = true;
            SubscribeToMods();
            HandleModCollectionChange(!oldActiveGameType.Equals(currentActiveGameType), revalidationLock);
            skipModCollectionSave = false;
        }

        /// <summary>
        /// Applies the sort.
        /// </summary>
        protected virtual void ApplySort()
        {
            switch (ModNameSortOrder.SortOrder)
            {
                case SortOrder.Asc:
                    SelectedMod = null;
                    SetSelectedModsState(SelectedMods.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToObservableCollection());
                    break;

                case SortOrder.Desc:
                    SelectedMod = null;
                    SetSelectedModsState(SelectedMods.OrderByDescending(x => x.Name, StringComparer.OrdinalIgnoreCase).ToObservableCollection());
                    break;
            }
        }

        /// <summary>
        /// Assigns the optional collection metadata.
        /// </summary>
        /// <param name="collection">The collection.</param>
        protected virtual void AssignOptionalCollectionMetadata(IModCollection collection)
        {
            var persistedMods = collectionModMembership.GetPersistedMembers(SelectedMods);
            collection.ModNames = [.. persistedMods.Select(p => p.Name)];
            collection.ModIds = persistedMods.Select(p =>
            {
                var result = DIResolver.Get<IModCollectionSourceInfo>();
                switch (p.Source)
                {
                    case ModSource.Steam:
                        result.SteamId = p.RemoteId;
                        break;

                    case ModSource.Paradox:
                        result.ParadoxId = p.RemoteId;
                        break;
                }

                return result;
            }).ToList();
        }

        /// <summary>
        /// Evals the game specific visibility.
        /// </summary>
        /// <param name="game">The game.</param>
        protected virtual void EvalGameSpecificVisibility(IGame game = null)
        {
            game ??= gameService.GetSelected();
            ShowAdvancedFeatures = game?.AdvancedFeatures == GameAdvancedFeatures.Full;
            SearchModsColSpan = ShowAdvancedFeatures ? 1 : 2;
        }

        /// <summary>
        /// Evaluates the highlight.
        /// </summary>
        protected virtual void EvaluateHighlight()
        {
            CreateClass = ModCollections == null || !ModCollections.Any() ? "CreateHighlight" : string.Empty;
        }

        /// <summary>
        /// export collection as an asynchronous operation.
        /// </summary>
        /// <param name="path">The path.</param>
        /// <param name="providerType">Type of the provider.</param>
        /// <returns>System.Threading.Tasks.Task.</returns>
        protected virtual async Task ExportCollectionAsync(string path, ImportProviderType providerType)
        {
            var id = interaction.BeginOperation();
            var collectionName = SelectedModCollection.Name;
            var exported = false;
            var compatibilityRejected = false;
            try
            {
                var overlayProgress = IronyFormatter.Format(interaction.GetText(LocalizationResources.Collection_Mods.Overlay_Import_Export_Progress), new { PercentDone = 0.ToLocalizedPercentage() });
                await TriggerOverlayAsync(id, true, interaction.GetText(LocalizationResources.Collection_Mods.Overlay_Exporting_Message), overlayProgress);
                var collection = modCollectionService.Get(collectionName);
                if (providerType == ImportProviderType.ParadoxLauncherJson)
                {
                    exported = await Task.Run(() => modCollectionService.ExportParadoxLauncherJsonAsync(path, collection)).ConfigureAwait(false);
                }
                else if (providerType == ImportProviderType.ParadoxLauncherJson202110)
                {
                    exported = await Task.Run(() => modCollectionService.ExportParadoxLauncher202110JsonAsync(path, collection)).ConfigureAwait(false);
                }
                else
                {
                    try
                    {
                        operationProgressCoordinator.SubscribeCollectionTransfer(id, false, Disposables, TriggerOverlay);
                        exported = await Task.Run(() => modCollectionService.ExportAsync(path, collection,
                            providerType == ImportProviderType.DefaultOrderOnly, providerType == ImportProviderType.DefaultWithAllMods)).ConfigureAwait(false);
                    }
                    finally
                    {
                        operationProgressCoordinator.CompleteCollectionTransfer();
                    }
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (PatchCompatibilityException)
            {
                compatibilityRejected = true;
            }
            catch (Exception ex)
            {
                DIResolver.Get<ILogger>().Error(ex, "Collection export failed.");
            }
            finally
            {
                await TriggerOverlayAsync(id, false);
            }

            if (exported)
            {
                var title = interaction.GetText(LocalizationResources.Notifications.CollectionExported.Title);
                var message = IronyFormatter.Format(interaction.GetText(LocalizationResources.Notifications.CollectionExported.Message), new { CollectionName = collectionName });
                interaction.Notify(title, message, NotificationType.Success);
            }
            else if (compatibilityRejected)
            {
                interaction.Notify(interaction.GetText(LocalizationResources.Compatibility.Title),
                    interaction.GetText(LocalizationResources.Compatibility.Patch), NotificationType.Error);
            }
            else
            {
                interaction.Notify(interaction.GetText(LocalizationResources.Notifications.CollectionExportFailed.Title),
                    interaction.GetText(LocalizationResources.Notifications.CollectionExportFailed.Message), NotificationType.Error);
            }
        }

        /// <summary>
        /// handle collection patch as an asynchronous operation.
        /// </summary>
        /// <param name="collection">The collection.</param>
        /// <returns>System.Threading.Tasks.Task.</returns>
        protected virtual async Task HandleCollectionPatchStateAsync(string collection)
        {
            var currentCollection = SelectedModCollection?.Name ?? string.Empty;
            if (activeGame != null && SelectedMods?.Count > 0)
            {
                ConflictSolverStateChanged?.Invoke(collection, true);
                if (!string.IsNullOrWhiteSpace(collection) && currentCollection.Equals(collection, StringComparison.OrdinalIgnoreCase) && SelectedModCollection!.Game.Equals(activeGame.Type))
                {
                    try
                    {
                        var result = await Task.Run(async () => await modPatchCollectionService.PatchModNeedsUpdateAsync(collection, SelectedMods.Select(p => p.DescriptorFile).ToList()));
                        ConflictSolverStateChanged?.Invoke(collection, !result);
                    }
                    catch (PatchCompatibilityException)
                    {
                        ConflictSolverStateChanged?.Invoke(collection, false);
                    }
                }
            }
            else
            {
                ConflictSolverStateChanged?.Invoke(collection, true);
            }
        }

        /// <summary>
        /// Handles the mod collection change.
        /// </summary>
        /// <param name="resetStack">if set to <c>true</c> [reset stack].</param>
        /// <param name="revalidationLock">The revalidation lock.</param>
        protected virtual void HandleModCollectionChange(bool resetStack,
            GameStateLockInfo revalidationLock = null)
        {
            if (presentingGameContext || awaitingAuthoritativeMods)
            {
                return;
            }

            if (!modReconciliationCoordinator.CanReconcile(activeGame ?? gameService.GetSelected(), revalidationLock))
            {
                return;
            }

            var localMods = Mods;
            EvaluateHighlight();
            if (!string.IsNullOrWhiteSpace(restoreCollectionSelection))
            {
                if (ModCollections?.Count() > 0)
                {
                    var restored = ModCollections.FirstOrDefault(p => p.Name.Equals(restoreCollectionSelection));
                    if (restored != null)
                    {
                        SelectedModCollection = restored;
                    }
                }

                restoreCollectionSelection = string.Empty;
            }

            var selectedMod = ExportCollection.CollectionName == SelectedModCollection?.Name && SelectedMod?.Game == activeGame?.Type
                ? SelectedMod : null;
            var existingCollection = modCollectionService.Get(SelectedModCollection?.Name ?? string.Empty);
            var previousSkipCollectionSave = skipModCollectionSave;
            var previousSkipSelectionSave = skipModSelectionSave;
            skipModCollectionSave = true;
            skipModSelectionSave = true;
            try
            {
                // Resolution selects live installed objects; suppress user-edit reactions before it starts.
                IReadOnlyCollection<IMod> resolvedMods = [];
                if (existingCollection?.Mods?.Count() > 0 && localMods != null &&
                    !modReconciliationCoordinator.TryResolve(activeGame, localMods, existingCollection, out resolvedMods,
                        revalidationLock))
                {
                    return;
                }

                ExportCollection.CollectionName = SelectedModCollection?.Name;
                SaveState(true);
                collectionModMembership.RestoreSelection(localMods, resolvedMods);

                var selectedMods = new ObservableCollection<IMod>();
                if (existingCollection?.Mods?.Count() > 0 && localMods != null)
                {
                    foreach (var mod in resolvedMods)
                    {
                        selectedMods.Add(mod);
                    }

                    var missingMods = resolvedMods.Where(p => p.IsVirtual).Select(p => $"{p.Name} ({p.DescriptorFile})").ToList();
                    if (modReconciliationCoordinator.ShouldShowOrdinaryWarning(activeGame?.Type, existingCollection.Game,
                            existingCollection.Name, resolvedMods.Where(p => p.IsVirtual).Select(p => p.DescriptorFile)))
                    {
                        var title = interaction.GetText(LocalizationResources.Collection_Mods.Prompts.ModsMissingTitle);
                        var message = IronyFormatter.Format(interaction.GetText(LocalizationResources.Collection_Mods.Prompts.ModsMissingMessage), new { Environment.NewLine, Mods = string.Join(Environment.NewLine, missingMods) });
                        Dispatcher.UIThread.SafeInvoke(() => interaction.PromptAsync(title, title, message, NotificationType.Warning, PromptType.OK));
                    }
                }

                if (resetStack)
                {
                    undoStack.Clear();
                    redoStack.Clear();
                }

                SetSelectedModsState(selectedMods, ignoreStack: true);
                AllModsEnabled = AreAllRealModsEnabled();
                InitSortersAndFilters(false);
                var restoredSelection = selectedMod ?? SelectedMod;
                ApplySort();
                SelectedMod = restoredSelection == null ? null : SelectedMods.FirstOrDefault(p =>
                    modService.AreModIdentitiesEquivalent(p, restoredSelection));
                SaveSelectedCollection();
            }
            finally
            {
                skipModCollectionSave = previousSkipCollectionSave;
                skipModSelectionSave = previousSkipSelectionSave;
            }
        }

        /// <summary>
        /// import collection as an asynchronous operation.
        /// </summary>
        /// <param name="path">The path.</param>
        /// <param name="type">The type.</param>
        /// <returns>System.Threading.Tasks.Task.</returns>
        protected virtual async Task ImportCollectionAsync(string path, ImportProviderType type)
        {
            List<string> modNames = null;
            NativeCollectionImportReview reviewed = null;

            async Task refuse(long operation, string key)
            {
                await TriggerOverlayAsync(operation, false);
                interaction.Notify(interaction.GetText(LocalizationResources.Compatibility.Title), interaction.GetText(key), NotificationType.Error);
            }

            Task<IModCollection> importInstance(IModCollection importData)
            {
                if (importData != null)
                {
                    importData.IsSelected = true;
                    modNames = importData.ModNames != null ? importData.ModNames.ToList() : [];
                    if (modCollectionService.Save(importData))
                    {
                        return Task.FromResult(importData);
                    }
                }

                return Task.FromResult((IModCollection)null);
            }

            var id = interaction.BeginOperation();
            var overlayProgress = IronyFormatter.Format(interaction.GetText(LocalizationResources.Collection_Mods.Overlay_Import_Export_Progress), new { PercentDone = 0.ToLocalizedPercentage() });
            await TriggerOverlayAsync(id, true, interaction.GetText(LocalizationResources.Collection_Mods.Overlay_Importing_Message), overlayProgress);
            IModCollection importData;
            try
            {
                if (type == ImportProviderType.Default)
                {
                    reviewed = await Task.Run(() => modCollectionService.ReviewNativeImportAsync(path));
                }
                importData = type switch
                {
                    ImportProviderType.Paradoxos => await modCollectionService.ImportParadoxosAsync(path),
                    ImportProviderType.Paradox => await modCollectionService.ImportParadoxAsync(),
                    ImportProviderType.ParadoxLauncher => await modCollectionService.ImportParadoxLauncherAsync(),
                    ImportProviderType.ParadoxLauncherBeta => await modCollectionService.ImportParadoxLauncherBetaAsync(),
                    ImportProviderType.ParadoxLauncherJson => await modCollectionService.ImportParadoxLauncherJsonAsync(path),
                    _ => reviewed?.Collection
                };
            }
            catch (IncompatibleCollectionArchiveException)
            {
                await refuse(id, LocalizationResources.Compatibility.Archive);
                return;
            }
            catch (PatchCompatibilityException)
            {
                await refuse(id, LocalizationResources.Compatibility.Patch);
                return;
            }
            if (importData == null)
            {
                await TriggerOverlayAsync(id, false);
                return;
            }

            bool proceed;
            if (reviewed?.Overwrites ?? modCollectionService.Exists(importData.Name))
            {
                var title = interaction.GetText(LocalizationResources.Collection_Mods.ImportPrompt.Title);
                var message = interaction.GetText(LocalizationResources.Collection_Mods.ImportPrompt.Message);
                if (reviewed != null)
                {
                    message += $"{Environment.NewLine}{reviewed.Game}{Environment.NewLine}{reviewed.PatchDirectory}{Environment.NewLine}{reviewed.ExportDirectory}";
                }
                proceed = await interaction.PromptAsync(title, title, message, NotificationType.Warning);
            }
            else
            {
                proceed = true;
            }

            string missingModsTitle = null;
            string missingModsMessage = null;
            async Task completeImport(IModCollection result)
            {
                modNames = result.ModNames?.ToList() ?? [];
                var game = gameService.Get().FirstOrDefault(p => p.Type.Equals(result.Game, StringComparison.OrdinalIgnoreCase));
                if (reviewed == null)
                {
                    await MessageBus.PublishAsync(new ActiveGameRequestEvent(game));
                    await MessageBus.PublishAsync(new ModListInstallRefreshRequestEvent(true));
                }
                else
                {
                    var activated = await Dispatcher.UIThread.SafeInvokeAsync(async () =>
                    {
                        await MessageBus.PublishAsync(new ActiveGameRequestEvent(game));
                        return string.Equals(gameService.GetSelected()?.Type, reviewed.Game, StringComparison.OrdinalIgnoreCase);
                    });
                    if (!activated)
                    {
                        await refuse(id, LocalizationResources.Compatibility.ImportRefresh);
                        return;
                    }

                    var refresh = new ModListInstallRefreshRequestEvent(true, reviewed.Game);
                    await MessageBus.PublishAsync(refresh);
                    if (refresh.ImportRefreshFailure is OperationCanceledException canceled)
                    {
                        System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(canceled).Throw();
                    }
                    if (!refresh.ImportRefreshSucceeded)
                    {
                        await refuse(id, LocalizationResources.Compatibility.ImportRefresh);
                        return;
                    }
                }
                var hasMods = result.Mods?.Any() == true;
                var hasMergedModNames = hasMods && modNames?.Count == result.Mods.Count();
                var mods = game != null ? await modService.GetAvailableModsAsync(game) ?? [] : [];
                if (reviewed != null && (game == null || !string.Equals(gameService.GetSelected()?.Type, reviewed.Game, StringComparison.OrdinalIgnoreCase) ||
                    !modReconciliationCoordinator.CanReconcile(game)))
                {
                    await refuse(id, LocalizationResources.Compatibility.ImportRefresh);
                    return;
                }
                if (hasMergedModNames && !string.IsNullOrWhiteSpace(result.MergedFolderName))
                {
                    var importedMods = new List<string>();
                    var descriptors = result.Mods.ToList();
                    var paths = result.ModPaths != null ? result.ModPaths.ToList() : [];
                    for (var i = 0; i < descriptors.Count; i++)
                    {
                        var descriptor = descriptors[i];
                        var name = modNames[i];
                        var mod = mods.FirstOrDefault(p => p.Name.Equals(name) && System.IO.Path.GetDirectoryName(p.FullPath)?.EndsWith(System.IO.Path.DirectorySeparatorChar + result.MergedFolderName) == true);
                        if (mod != null)
                        {
                            importedMods.Add(mod.DescriptorFile);
                        }
                        else
                        {
                            if (descriptors.Count == paths.Count)
                            {
                                var existingMod = mods.FirstOrDefault(p => p.DescriptorFile.Equals(descriptor, StringComparison.OrdinalIgnoreCase));
                                existingMod ??= mods.FirstOrDefault(p => p.FullPath?.Equals(paths[i], StringComparison.OrdinalIgnoreCase) == true);
                                importedMods.Add(existingMod != null ? existingMod.DescriptorFile : descriptor);
                            }
                            else
                            {
                                importedMods.Add(descriptor);
                            }
                        }
                    }

                    var previousOrder = result.Mods;
                    result.Mods = importedMods;
                    if (!modCollectionService.Save(result) && reviewed != null)
                    {
                        result.Mods = previousOrder;
                        await refuse(id, LocalizationResources.Compatibility.ImportRefresh);
                        return;
                    }
                }

                var modDescriptorPaths = result.Mods != null ? result.Mods.ToList() : [];
                var modPaths = result.ModPaths != null ? result.ModPaths.ToList() : [];
                restoreCollectionSelection = result.Name;
                modReconciliationCoordinator.BeginImport(game, result.Name);

                LoadModCollections();
                var showImportNotification = true;

                // Check if any mods do not exist
                if (hasMods && modReconciliationCoordinator.CanReconcile(game))
                {
                    var nonExistingModPaths = modDescriptorPaths.Where(p => !mods.Any(m => m.DescriptorFile.Equals(p, StringComparison.OrdinalIgnoreCase)));
                    if (nonExistingModPaths.Any())
                    {
                        var nonExistingModNames = new List<string>();
                        var hasModNames = modNames != null && modNames.Count != 0 && modDescriptorPaths.Count == modNames.Count;
                        foreach (var item in nonExistingModPaths)
                        {
                            var index = modDescriptorPaths.IndexOf(item);
                            var isInvalid = true;
                            if (modPaths.Count == modDescriptorPaths.Count)
                            {
                                var modPath = modPaths[index];
                                if (mods.Any(p => p.FullPath?.Equals(modPath, StringComparison.OrdinalIgnoreCase) == true))
                                {
                                    isInvalid = false;
                                }
                            }

                            if (isInvalid)
                            {
                                nonExistingModNames.Add(hasModNames ? $"{modNames[index]} ({item})" : item);
                            }
                        }

                        if (nonExistingModNames.Count != 0)
                        {
                            missingModsTitle = interaction.GetText(LocalizationResources.Collection_Mods.ImportNonExistingMods.Title);
                            missingModsMessage = IronyFormatter.Format(interaction.GetText(LocalizationResources.Collection_Mods.ImportNonExistingMods.Message),
                                new { Environment.NewLine, Mods = string.Join(Environment.NewLine, nonExistingModNames) });

                            showImportNotification = false;
                            var title = interaction.GetText(LocalizationResources.Notifications.CollectionImported.Title);
                            var message = IronyFormatter.Format(interaction.GetText(LocalizationResources.Notifications.CollectionImported.Message), new { CollectionName = result.Name });
                            interaction.Notify(title, message, NotificationType.Warning);
                        }
                    }
                }

                if (showImportNotification)
                {
                    var title = interaction.GetText(LocalizationResources.Notifications.CollectionImported.Title);
                    var message = IronyFormatter.Format(interaction.GetText(LocalizationResources.Notifications.CollectionImported.Message), new { CollectionName = result.Name });
                    interaction.Notify(title, message, NotificationType.Success);
                }
            }

            if (proceed)
            {
                try
                {
                    if (type == ImportProviderType.Default)
                    {
                        operationProgressCoordinator.SubscribeCollectionTransfer(id, true, Disposables, TriggerOverlay);
                        try
                        {
                            await modCollectionService.ImportReviewedAsync(path, reviewed, completeImport);
                        }
                        finally
                        {
                            operationProgressCoordinator.CompleteCollectionTransfer();
                        }
                    }
                    else if (await importInstance(importData) is { } result)
                    {
                        await completeImport(result);
                    }
                }
                catch (IncompatibleCollectionArchiveException)
                {
                    await refuse(id, LocalizationResources.Compatibility.Archive);
                    return;
                }
                catch (PatchCompatibilityException)
                {
                    await refuse(id, LocalizationResources.Compatibility.Patch);
                    return;
                }
                catch (CollectionImportChangedException)
                {
                    await refuse(id, LocalizationResources.Compatibility.ChangedArchive);
                    return;
                }
                catch (OperationCanceledException)
                {
                    await TriggerOverlayAsync(id, false);
                    throw;
                }
            }

            await TriggerOverlayAsync(id, false);
            if (missingModsTitle != null)
            {
                await interaction.PromptAsync(missingModsTitle, missingModsTitle, missingModsMessage, NotificationType.Warning, PromptType.OK);
            }
        }

        /// <summary>
        /// Initializes the explicit virtual collection-member removal command.
        /// </summary>
        /// <param name="disposables">The activation disposables.</param>
        protected virtual void InitializeRemoveFromCollectionCommand(CompositeDisposable disposables)
        {
            RemoveFromCollectionCommand = ReactiveCommand.Create(() =>
            {
                var virtualMod = ContextMenuMod;
                var isCollectionMember = virtualMod != null && SelectedMods?.Any(p =>
                    modService.AreModIdentitiesEquivalent(p, virtualMod)) == true;
                if (virtualMod?.IsVirtual != true || !isCollectionMember)
                {
                    return;
                }

                SetSelectedModsState(collectionModMembership.RemoveVirtual(SelectedMods, virtualMod), evaluatePatchState: false);
                SaveSelectedCollection(true);
                AllModsEnabled = AreAllRealModsEnabled();
            }).DisposeWith(disposables);
        }

        /// <summary>
        /// Initializes the sorters and filters.
        /// </summary>
        /// <param name="setFlag">if set to <c>true</c> [set flag].</param>
        protected virtual void InitSortersAndFilters(bool setFlag = true)
        {
            if (setFlag)
            {
                skipModSelectionSave = true;
            }

            var state = presentationCoordinator.Restore(SearchModsWatermark, ModName);
            CollectionJumpOnPositionChange = state.JumpOnPositionChange;
            var context = (Game: activeGame?.Type, Collection: SelectedModCollection?.Name);
            if (!awaitingAuthoritativeMods && context.Game != null && context.Collection != null)
            {
                if (savedSelectionContext == default)
                {
                    savedSelectionContext = context;
                }

                SelectedMod = savedSelectionContext == context && !string.IsNullOrWhiteSpace(state.SelectedDescriptor)
                    ? SelectedMods?.FirstOrDefault(p => p.DescriptorFile.Equals(state.SelectedDescriptor, StringComparison.OrdinalIgnoreCase))
                    : null;
            }

            RecognizeSortOrder(SelectedModCollection);
            if (setFlag)
            {
                skipModSelectionSave = false;
            }
        }

        /// <summary>
        /// Loads the mod collections.
        /// </summary>
        /// <param name="recognizeSortOrder">if set to <c>true</c> [recognize sort order].</param>
        protected virtual void LoadModCollections(bool recognizeSortOrder = true)
        {
            ModCollections = modCollectionService.GetAll();
            var selected = ModCollections?.FirstOrDefault(p => p.IsSelected);
            if (selected != null)
            {
                SelectedModCollection = selected;
                if (recognizeSortOrder)
                {
                    RecognizeSortOrder(selected);
                }
            }
        }

        /// <summary>
        /// Called when [activated].
        /// </summary>
        /// <param name="disposables">The disposables.</param>
        protected override void OnActivated(CompositeDisposable disposables)
        {
            EvaluateHighlight();
            EvalGameSpecificVisibility();
            if (!awaitingAuthoritativeMods)
            {
                SetSelectedModsState(Mods != null ? Mods.Where(p => p.IsSelected).ToObservableCollection() : []);
                SubscribeToMods();
            }
            else if (SelectedMods == null)
            {
                SelectedMods = [];
                ModifyCollection.SelectedMods = SelectedMods;
            }

            skipModSelectionSave = true;
            InitSortersAndFilters(false);
            LoadModCollections(false);
            ApplySort();
            skipModSelectionSave = false;

            var allowModSelectionEnabled = this.WhenAnyValue(v => v.AllowModSelection);

            CreateCommand = ReactiveCommand.Create(() =>
            {
                if (gameService.GetSelected() != null)
                {
                    EnteringNewCollection = true;
                    MessageBus.Publish(new AllowEnterHotKeysEvent(true));
                    AddNewCollection.NewCollectionName = string.Empty;
                    AddNewCollection.RenamingCollection = null;
                }
            }).DisposeWith(disposables);

            RemoveCommand = ReactiveCommand.CreateFromTask(async () =>
            {
                if (SelectedModCollection != null)
                {
                    await RemoveCollectionAsync(SelectedModCollection.Name);
                }
            }, allowModSelectionEnabled).DisposeWith(disposables);

            this.WhenAnyValue(c => c.SelectedModCollection).Subscribe(o =>
            {
                ModifyCollection.ActiveCollection = o;
                PatchMod.SetParameters(o);
                HandleModCollectionChange(true);
            }).DisposeWith(disposables);

            // ReSharper disable once RedundantBoolCompare
            this.WhenAnyValue(v => v.AddNewCollection.IsActivated).Where(p => p == true).Subscribe(_ =>
            {
                AddNewCollection.CreateCommand.Merge(AddNewCollection.CancelCommand.Select(_ => new CommandResult<string>(string.Empty, CommandState.NotExecuted))).Subscribe(result =>
                {
                    var notification = new { CollectionName = result.Result };
                    switch (result.State)
                    {
                        case CommandState.Success:
                            skipModCollectionSave = true;
                            var id = interaction.BeginOperation();
                            if (Mods != null)
                            {
                                foreach (var mod in Mods)
                                {
                                    mod.IsSelected = false;
                                }
                            }

                            SetSelectedModsState(Mods != null ? Mods.Where(p => p.IsSelected).ToObservableCollection() : []);
                            AllModsEnabled = AreAllRealModsEnabled();
                            LoadModCollections();
                            SaveState();
                            skipModCollectionSave = EnteringNewCollection = false;
                            MessageBus.Publish(new AllowEnterHotKeysEvent(false));
                            string successTitle;
                            string successMessage;
                            if (AddNewCollection.RenamingCollection != null)
                            {
                                successTitle = interaction.GetText(LocalizationResources.Notifications.CollectionRenamed.Title);
                                successMessage = interaction.GetText(LocalizationResources.Notifications.CollectionRenamed.Message);
                                interaction.Notify(successTitle, successMessage, NotificationType.Success);
                                PatchMod.SetParameters(SelectedModCollection);
                            }
                            else
                            {
                                TriggerOverlay(id, false);
                                successTitle = interaction.GetText(LocalizationResources.Notifications.CollectionCreated.Title);
                                successMessage = IronyFormatter.Format(interaction.GetText(LocalizationResources.Notifications.CollectionCreated.Message), notification);
                                interaction.Notify(successTitle, successMessage, NotificationType.Success);
                            }

                            break;

                        case CommandState.IncompatiblePatch:
                            interaction.Notify(interaction.GetText(LocalizationResources.Compatibility.Title),
                                interaction.GetText(LocalizationResources.Compatibility.Patch), NotificationType.Error);
                            break;

                        case CommandState.Exists:
                            var existsTitle = interaction.GetText(LocalizationResources.Notifications.CollectionExists.Title);
                            var existsMessage = IronyFormatter.Format(interaction.GetText(LocalizationResources.Notifications.CollectionExists.Message), notification);
                            interaction.Notify(existsTitle, existsMessage, NotificationType.Warning);
                            break;

                        case CommandState.NotExecuted:
                            MessageBus.Publish(new AllowEnterHotKeysEvent(false));
                            EnteringNewCollection = false;
                            break;
                    }
                }).DisposeWith(disposables);
            }).DisposeWith(disposables);

            this.WhenAnyValue(v => v.ExportCollection.IsActivated).Where(p => p).Subscribe(_ =>
            {
                Observable.Merge(ExportCollection.ExportCommand.Select(p => Tuple.Create(ImportActionType.Export, p, ImportProviderType.Default)),
                        ExportCollection.ExportOrderOnlyCommand.Select(p => Tuple.Create(ImportActionType.Export, p, ImportProviderType.DefaultOrderOnly)),
                        ExportCollection.ExportWholeCollectionCommand.Select(p => Tuple.Create(ImportActionType.Export, p, ImportProviderType.DefaultWithAllMods)),
                        ExportCollection.ImportCommand.Select(p => Tuple.Create(ImportActionType.Import, p, ImportProviderType.Default)),
                        ExportCollection.ImportOtherParadoxosCommand.Select(p => Tuple.Create(ImportActionType.Import, p, ImportProviderType.Paradoxos)),
                        ExportCollection.ImportOtherParadoxCommand.Select(p => Tuple.Create(ImportActionType.Import, p, ImportProviderType.Paradox)),
                        ExportCollection.ImportOtherParadoxLauncherCommand.Select(p => Tuple.Create(ImportActionType.Import, p, ImportProviderType.ParadoxLauncher)),
                        ExportCollection.ImportOtherParadoxLauncherBetaCommand.Select(p => Tuple.Create(ImportActionType.Import, p, ImportProviderType.ParadoxLauncherBeta)),
                        ExportCollection.ImportOtherParadoxLauncherJsonCommand.Select(p => Tuple.Create(ImportActionType.Import, p, ImportProviderType.ParadoxLauncherJson)),
                        ExportCollection.ExportParadoxLauncherJsonCommand.Select(p => Tuple.Create(ImportActionType.Export, p, ImportProviderType.ParadoxLauncherJson)),
                        ExportCollection.ExportParadoxLauncherJson202110Command.Select(p => Tuple.Create(ImportActionType.Export, p, ImportProviderType.ParadoxLauncherJson202110)))
                    .Subscribe(async s =>
                    {
                        if (s.Item2.State == CommandState.Success)
                        {
                            if (s.Item1 == ImportActionType.Export)
                            {
                                await ExportCollectionAsync(s.Item2.Result, s.Item3);
                            }
                            else
                            {
                                try
                                {
                                    await ImportCollectionAsync(s.Item2.Result, s.Item3);
                                }
                                catch (OperationCanceledException)
                                {
                                    // The import owns overlay cleanup and does not report success on cancellation.
                                }
                            }
                        }
                    }).DisposeWith(disposables);
            }).DisposeWith(disposables);

            this.WhenAnyValue(v => v.ModifyCollection.IsActivated).Where(p => p).Subscribe(_ =>
            {
                Observable.Merge(ModifyCollection.RenameCommand, ModifyCollection.DuplicateCommand, ModifyCollection.MergeBasicCommand, ModifyCollection.MergeCompressCommand).Subscribe(s =>
                {
                    if (SelectedModCollection == null)
                    {
                        return;
                    }

                    if (s.Result == ModifyAction.Rename)
                    {
                        EnteringNewCollection = true;
                        MessageBus.Publish(new AllowEnterHotKeysEvent(true));
                        AddNewCollection.RenamingCollection = SelectedModCollection;
                        AddNewCollection.NewCollectionName = SelectedModCollection.Name;
                    }
                    else if (s.Result == ModifyAction.Merge)
                    {
                        if (s.State == CommandState.Success)
                        {
                            ModCollections = modCollectionService.GetAll();
                            var selected = ModCollections?.FirstOrDefault(p => p.IsSelected);
                            restoreCollectionSelection = selected!.Name;
                            NeedsModListRefresh = true;
                            var existsTitle = interaction.GetText(LocalizationResources.Notifications.CollectionMerged.Title);
                            var existsMessage = interaction.GetText(LocalizationResources.Notifications.CollectionMerged.Message);
                            interaction.Notify(existsTitle, existsMessage, NotificationType.Success);
                            NeedsModListRefresh = false;
                        }
                    }
                    else if (s.Result == ModifyAction.Duplicate)
                    {
                        if (s.State == CommandState.Success)
                        {
                            skipModCollectionSave = true;
                            if (Mods != null)
                            {
                                foreach (var mod in Mods)
                                {
                                    mod.IsSelected = false;
                                }
                            }

                            SetSelectedModsState(Mods != null ? Mods.Where(p => p.IsSelected).ToObservableCollection() : []);
                            AllModsEnabled = AreAllRealModsEnabled();
                            LoadModCollections();
                            SaveState();
                            skipModCollectionSave = EnteringNewCollection = false;
                            MessageBus.Publish(new AllowEnterHotKeysEvent(false));
                            var existsTitle = interaction.GetText(LocalizationResources.Notifications.CollectionDuplicated.Title);
                            var existsMessage = interaction.GetText(LocalizationResources.Notifications.CollectionDuplicated.Message);
                            interaction.Notify(existsTitle, existsMessage, NotificationType.Success);
                        }
                    }
                }).DisposeWith(disposables);
            }).DisposeWith(disposables);

            this.WhenAnyValue(s => s.SearchMods.IsActivated).Where(p => p).Subscribe(_ =>
            {
                this.WhenAnyValue(s => s.SearchMods.Text).Subscribe(async s =>
                {
                    skipModSelectionSave = true;
                    if (!string.IsNullOrWhiteSpace(s) && SelectedMods != null)
                    {
                        if (SelectedMods.Any(p => p.AchievementStatus == AchievementStatus.NotEvaluated) && modService.QueryContainsAchievements(s))
                        {
                            await MessageBus.PublishAsync(new EvalModAchievementsCompatibilityEvent(Mods, true, true));
                        }

                        SelectedMod = modService.FindMod(SelectedMods, s, false, null);
                    }

                    var modCount = SelectedModCollection?.Mods.Count();
                    var selectedModsCount = SelectedMods?.Count;

                    // Save only if the collection is fully loaded
                    if (modCount.GetValueOrDefault() == selectedModsCount.GetValueOrDefault())
                    {
                        if (string.IsNullOrWhiteSpace(s))
                        {
                            SelectedMod = null;
                        }

                        SaveState();
                    }

                    skipModSelectionSave = false;
                }).DisposeWith(disposables);

                SearchMods.DownArrowCommand.Merge(SearchMods.UpArrowCommand).Subscribe(async s =>
                {
                    if (SelectedMods == null)
                    {
                        return;
                    }

                    skipModSelectionSave = true;
                    var index = -1;
                    if (SelectedMod != null)
                    {
                        index = SelectedMods.IndexOf(SelectedMod);
                    }

                    var searchString = SearchMods.Text ?? string.Empty;
                    if (!s.Result)
                    {
                        if (SelectedMods.Any(p => p.AchievementStatus == AchievementStatus.NotEvaluated) && modService.QueryContainsAchievements(searchString))
                        {
                            await MessageBus.PublishAsync(new EvalModAchievementsCompatibilityEvent(Mods, true, true));
                        }

                        var mod = modService.FindMod(SelectedMods, searchString, false, index + 1);
                        if (mod != null && mod != SelectedMod)
                        {
                            SelectedMod = mod;
                        }
                    }
                    else
                    {
                        var reverseIndex = SelectedMods.Count - index;
                        if (SelectedMods.Any(p => p.AchievementStatus == AchievementStatus.NotEvaluated) && modService.QueryContainsAchievements(searchString))
                        {
                            await MessageBus.PublishAsync(new EvalModAchievementsCompatibilityEvent(Mods, true, true));
                        }

                        var mod = modService.FindMod(SelectedMods, searchString, true, reverseIndex);
                        if (mod != null && mod != SelectedMod)
                        {
                            SelectedMod = mod;
                        }
                    }

                    skipModSelectionSave = false;
                    SaveState();
                }).DisposeWith(disposables);
            }).DisposeWith(disposables);

            // ReSharper disable once RedundantBoolCompare
            this.WhenAnyValue(s => s.ModNameSortOrder.IsActivated).Where(p => p == true).Subscribe(_ =>
            {
                ModNameSortOrder.SortCommand.Subscribe(_ =>
                {
                    ApplySort();
                    SaveState();
                    SaveSelectedCollection();
                }).DisposeWith(disposables);
            }).DisposeWith(disposables);

            EnableAllCommand = ReactiveCommand.Create(() =>
            {
                skipModCollectionSave = true;
                if (SelectedMods?.Count > 0)
                {
                    SetSelectedModsState(collectionModMembership.DisableAllRealMods(SelectedMods));
                    SaveSelectedCollection();
                }

                skipModCollectionSave = false;
            }).DisposeWith(disposables);

            InitializeRemoveFromCollectionCommand(disposables);

            OpenUrlCommand = ReactiveCommand.Create(() =>
            {
                var url = GetContextMenuModUrl();
                if (!string.IsNullOrWhiteSpace(url))
                {
                    interaction.OpenAsync(url).ConfigureAwait(true);
                }
            }).DisposeWith(disposables);

            CopyUrlCommand = ReactiveCommand.Create(() =>
            {
                var url = GetContextMenuModUrl();
                if (!string.IsNullOrWhiteSpace(url))
                {
                    interaction.CopyAsync(url).ConfigureAwait(true);
                }
            }).DisposeWith(disposables);

            OpenInSteamCommand = ReactiveCommand.CreateFromTask(async () =>
            {
                var url = GetContextMenuModSteamUrl();
                if (!string.IsNullOrWhiteSpace(url))
                {
                    var args = gameService.GetLaunchSettings(activeGame);
                    var launchDefault = true;
                    if (gameService.IsFlatpakSteamGame(args))
                    {
                        // ReSharper disable once StringLiteralTypo
                        if (await interaction.OpenFlatpakAsync("com.valvesoftware.Steam", args.ExecutableLocation))
                        {
                            launchDefault = false;
                        }
                    }

                    if (launchDefault)
                    {
                        await interaction.OpenAsync(url).ConfigureAwait(true);
                    }
                }
            }).DisposeWith(disposables);

            OpenInAssociatedAppCommand = ReactiveCommand.Create(() =>
            {
                if (!string.IsNullOrWhiteSpace(ContextMenuMod?.FullPath))
                {
                    interaction.OpenAsync(ContextMenuMod.FullPath).ConfigureAwait(true);
                }
            }).DisposeWith(disposables);

            CopyModPathCommand = ReactiveCommand.Create(() =>
            {
                if (!string.IsNullOrWhiteSpace(ContextMenuMod?.FullPath))
                {
                    interaction.CopyAsync(ContextMenuMod.FullPath).ConfigureAwait(true);
                }
            }).DisposeWith(disposables);

            this.WhenAnyValue(p => p.AllowModSelection).Subscribe(s =>
            {
                ExportCollection.AllowModSelection = s;
                ModifyCollection.AllowModSelection = s;
            }).DisposeWith(disposables);

            this.WhenAnyValue(p => p.CollectionJumpOnPositionChange).Subscribe(_ =>
            {
                SetAutoFocusLabel();
            }).DisposeWith(disposables);

            CollectionJumpOnPositionChangeCommand = ReactiveCommand.Create(() =>
            {
                CollectionJumpOnPositionChange = !CollectionJumpOnPositionChange;
                SaveState();
            }).DisposeWith(disposables);

            ExportCollectionToClipboardCommand = ReactiveCommand.CreateFromTask(async () =>
            {
                await ExportModsAsync();
            }).DisposeWith(disposables);

            ExportCollectionToClipboardFullCommand = ReactiveCommand.CreateFromTask(async () =>
            {
                await ExportModsAsync(true);
            });

            ImportCollectionFromClipboardCommand = ReactiveCommand.CreateFromTask(async () =>
            {
                var text = await interaction.GetClipboardTextAsync();
                if (!string.IsNullOrWhiteSpace(text))
                {
                    var modNames = text.SplitOnNewLine().Select(p => p.Trim().Split(ClipboardSeparator, StringSplitOptions.RemoveEmptyEntries)[0]);
                    if (modNames.Any(p => Mods.Any(m => m.Name.Equals(p, StringComparison.OrdinalIgnoreCase))))
                    {
                        var title = interaction.GetText(LocalizationResources.Collection_Mods.ImportFromClipboard.PromptTitle);
                        var message = interaction.GetText(LocalizationResources.Collection_Mods.ImportFromClipboard.PromptMessage);
                        if (await interaction.PromptAsync(title, title, message, NotificationType.Warning))
                        {
                            await MessageBus.PublishAsync(new ModListInstallRefreshRequestEvent(true));
                            skipModSelectionSave = true;
                            skipModCollectionSave = true;
                            var mods = new List<IMod>();
                            foreach (var item in Mods)
                            {
                                item.IsSelected = modNames.Any(p => p.Equals(item.Name));
                                if (item.IsSelected)
                                {
                                    mods.Add(item);
                                }
                            }

                            SetSelectedModsState(mods.OrderBy(p => modNames.IndexOf(p.Name)).ToObservableCollection());
                            AllModsEnabled = AreAllRealModsEnabled();
                            InitSortersAndFilters(false);
                            SaveSelectedCollection();
                            RecognizeSortOrder(SelectedModCollection);
                            skipModCollectionSave = false;
                            skipModSelectionSave = false;
                            var nonExistingMods = modNames.Where(p => !mods.Any(m => m.Name.Equals(p)));
                            if (nonExistingMods.Any())
                            {
                                var notExistingModTitle = interaction.GetText(LocalizationResources.Collection_Mods.ImportNonExistingMods.Title);
                                var nonExistingModMessage = IronyFormatter.Format(interaction.GetText(LocalizationResources.Collection_Mods.ImportNonExistingMods.Message),
                                    new { Environment.NewLine, Mods = string.Join(Environment.NewLine, nonExistingMods) });
                                await interaction.PromptAsync(notExistingModTitle, notExistingModTitle, nonExistingModMessage, NotificationType.Warning, PromptType.OK);
                            }
                        }
                    }
                }
            }).DisposeWith(disposables);

            IDisposable reportDisposable = null;

            void registerReportHandlers(long id, bool useImportOverlay = false)
            {
                reportDisposable = operationProgressCoordinator.SubscribeReport(id, useImportOverlay, disposables, TriggerOverlay);
            }

            ImportReportCommand = ReactiveCommand.CreateFromTask(async () =>
            {
                var title = interaction.GetText(LocalizationResources.Collection_Mods.FileHash.DialogTitleImport);
                var path = await interaction.SelectFileAsync(title, SelectedModCollection?.Name, Shared.Constants.JsonExtensionWithoutDot);
                if (!string.IsNullOrWhiteSpace(path))
                {
                    var id = interaction.BeginOperation();
                    await TriggerOverlayAsync(id, true, interaction.GetText(LocalizationResources.Collection_Mods.FileHash.ImportOverlay));
                    registerReportHandlers(id, true);
                    var rawReports = await reportExportService.ImportAsync(path);
                    var reports = new List<IHashReport>();
                    var collectionReports = await Task.Run(() => modCollectionService.ImportHashReportAsync(SelectedMods, rawReports.ToList()));
                    if (collectionReports != null && collectionReports.Any())
                    {
                        reports.AddRange(collectionReports);
                    }

                    var gameReports = await Task.Run(() => gameService.ImportHashReportAsync(activeGame, rawReports.ToList()));
                    if (gameReports != null && gameReports.Any())
                    {
                        reports.AddRange(gameReports);
                    }

                    if (reports.Count != 0)
                    {
                        await TriggerOverlayAsync(id, false);
                        HashReportView.SetParameters(reports);
                    }
                    else
                    {
                        await TriggerOverlayAsync(id, false);
                        interaction.Notify(interaction.GetText(LocalizationResources.Notifications.ReportValid.Title),
                            interaction.GetText(LocalizationResources.Notifications.ReportValid.Message), NotificationType.Success);
                    }

                    reportDisposable?.Dispose();
                }
            }).DisposeWith(disposables);

            ExportCollectionReportCommand = ReactiveCommand.CreateFromTask(async () =>
            {
                var title = interaction.GetText(LocalizationResources.Collection_Mods.FileHash.DialogTitleExport);
                var path = await interaction.SelectSavePathAsync(title, SelectedModCollection?.Name, Shared.Constants.JsonExtensionWithoutDot);
                if (!string.IsNullOrWhiteSpace(path))
                {
                    var id = interaction.BeginOperation();
                    await TriggerOverlayAsync(id, true, interaction.GetText(LocalizationResources.Collection_Mods.FileHash.ExportOverlay));
                    registerReportHandlers(id);
                    if (await Task.Run(() => modCollectionService.ExportHashReportAsync(SelectedMods.Where(p => !p.IsVirtual), path)))
                    {
                        interaction.Notify(interaction.GetText(LocalizationResources.Notifications.ReportExported.Title),
                            interaction.GetText(LocalizationResources.Notifications.ReportExported.Message), NotificationType.Success);
                    }

                    await TriggerOverlayAsync(id, false);
                    reportDisposable?.Dispose();
                }
            }).DisposeWith(disposables);

            ExportGameReportCommand = ReactiveCommand.CreateFromTask(async () =>
            {
                var title = interaction.GetText(LocalizationResources.Collection_Mods.FileHash.DialogTitleExport);
                var path = await interaction.SelectSavePathAsync(title, activeGame?.Name, Shared.Constants.JsonExtensionWithoutDot);
                if (!string.IsNullOrWhiteSpace(path))
                {
                    var id = interaction.BeginOperation();
                    await TriggerOverlayAsync(id, true, interaction.GetText(LocalizationResources.Collection_Mods.FileHash.ExportOverlay));
                    registerReportHandlers(id);
                    if (await Task.Run(() => gameService.ExportHashReportAsync(activeGame, path)))
                    {
                        interaction.Notify(interaction.GetText(LocalizationResources.Notifications.ReportExported.Title),
                            interaction.GetText(LocalizationResources.Notifications.ReportExported.Message), NotificationType.Success);
                    }

                    await TriggerOverlayAsync(id, false);
                    reportDisposable?.Dispose();
                }
            }).DisposeWith(disposables);

            UndoCommand = ReactiveCommand.Create(PerformUndo).DisposeWith(disposables);

            RedoCommand = ReactiveCommand.Create(PerformRedo).DisposeWith(disposables);

            this.WhenAnyValue(p => p.SelectedMod).Where(_ => !skipModSelectionSave).Subscribe(_ =>
            {
                var modCount = SelectedModCollection?.Mods.Count();
                var selectedModsCount = SelectedMods?.Count;

                // Save only if the collection is fully loaded
                if (modCount.GetValueOrDefault() == selectedModsCount.GetValueOrDefault())
                {
                    SaveState();
                }
            }).DisposeWith(disposables);

            eventCoordinator.SubscribeHotkeys(async hotkey =>
            {
                var mod = HoveredMod;
                if (mod != null)
                {
                    var order = mod.Order;
                    var delay = 50;
                    switch (hotkey.Hotkey)
                    {
                        case Enums.HotKeys.Ctrl_Up:
                            await Task.Delay(delay);
                            order--;
                            break;

                        case Enums.HotKeys.Ctrl_Down:
                            await Task.Delay(delay);
                            order++;
                            break;

                        case Enums.HotKeys.Ctrl_Shift_Up:
                            await Task.Delay(delay);
                            order = 1;
                            break;

                        case Enums.HotKeys.Ctrl_Shift_Down:
                            await Task.Delay(delay);
                            order = MaxOrder;
                            break;

                        case Enums.HotKeys.Ctrl_Z:
                            await Dispatcher.UIThread.SafeInvokeAsync(PerformUndo);
                            break;

                        case Enums.HotKeys.Ctrl_Y:
                            await Dispatcher.UIThread.SafeInvokeAsync(PerformRedo);
                            break;
                    }

                    if (!(order < 1 || order > MaxOrder) && order != mod.Order)
                    {
                        // Check access because it's probably coming from a background thread
                        await Dispatcher.UIThread.SafeInvokeAsync(() => mod.Order = order);
                    }
                }
            }).DisposeWith(disposables);

            // ReSharper disable once RedundantBoolCompare
            this.WhenAnyValue(p => p.PatchMod.IsActivated).Where(p => p == true).Subscribe(_ =>
            {
                // ReSharper disable once RedundantBoolCompare
                this.WhenAnyValue(p => p.PatchMod.PatchDeleted).Where(p => p == true).Subscribe(_ =>
                {
                    modPatchCollectionService.InvalidatePatchModState(PatchMod.CollectionName);
                    modPatchCollectionService.ResetPatchStateCache();
                    HandleCollectionPatchStateAsync(SelectedModCollection?.Name).ConfigureAwait(false);
                }).DisposeWith(disposables);
            }).DisposeWith(disposables);

            eventCoordinator.SubscribeCollectionChanges(s =>
            {
                if (s is { ModCollection: not null } && ModCollections != null && ModCollections.Any())
                {
                    if (SelectedModCollection != null && !SelectedModCollection.Name.Equals(s.ModCollection.Name, StringComparison.OrdinalIgnoreCase))
                    {
                        var mod = ModCollections.FirstOrDefault(p => p.Name.Equals(s.ModCollection.Name, StringComparison.OrdinalIgnoreCase));
                        if (mod != null)
                        {
                            SelectedModCollection = mod;
                        }
                    }
                }
            }).DisposeWith(disposables);

            base.OnActivated(disposables);
        }

        /// <summary>
        /// Called when [selected game changed].
        /// </summary>
        /// <param name="game">The game.</param>
        protected override void OnSelectedGameChanged(IGame game)
        {
            base.OnSelectedGameChanged(game);
            EvalGameSpecificVisibility(game);
        }

        /// <summary>
        /// perform mod reorder as an asynchronous operation.
        /// </summary>
        /// <param name="instant">if set to <c>true</c> [instant].</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>System.Threading.Tasks.Task.</returns>
        protected virtual async Task PerformModReorderAsync(bool instant, CancellationToken cancellationToken)
        {
            if (!instant)
            {
                await Task.Delay(450, cancellationToken);
            }

            if (!cancellationToken.IsCancellationRequested)
            {
                if (SelectedMods != null)
                {
                    using var mutex = await reorderLock.LockAsync(cancellationToken);
                    if (!reorderQueue.IsEmpty)
                    {
                        presentationCoordinator.SetScrollState(false);
                        skipModSelectionSave = true;
                        var mods = SelectedMods.Select(m => new OrderedMod { Order = m.Order, Mod = m }).ToList();
                        foreach (var mod in reorderQueue)
                        {
                            var swapItem = mods.FirstOrDefault(p => p.Order.Equals(mod.Order) && p.Mod != mod);
                            var modItem = mods.FirstOrDefault(p => p.Mod == mod);
                            if (swapItem != null && modItem != null)
                            {
                                var index = mods.IndexOf(swapItem);
                                mods.Remove(modItem);
                                mods.Insert(index, modItem);
                                index = mods.IndexOf(swapItem);
                                for (var i = 0; i <= index; i++)
                                {
                                    if (reorderQueue.All(m => m != mods[i].Mod))
                                    {
                                        mods[i].Order = i + 1;
                                    }
                                }
                            }
                        }

                        SetSelectedModsState(mods.Select(p => p.Mod).ToList());
                        if (CollectionJumpOnPositionChange)
                        {
                            SelectedMod = reorderQueue.Last();
                        }

                        if (!string.IsNullOrWhiteSpace(SelectedModCollection?.Name))
                        {
                            SaveSelectedCollection();
                        }

                        SaveState();
                        RecognizeSortOrder(SelectedModCollection);
                        ModReordered?.Invoke(reorderQueue.Last(), instant);
                        skipModSelectionSave = false;
                        reorderQueue.Clear();
                        presentationCoordinator.SetScrollState(true);
                    }
                }
            }
        }

        /// <summary>
        /// Performs the redo.
        /// </summary>
        protected virtual void PerformRedo()
        {
            if (redoStack.Count == 0)
            {
                return;
            }

            undoStack.Push(CaptureCollectionMembership(SelectedMods));
            PerformRedoUndoOrdering(redoStack.Pop());
        }

        /// <summary>
        /// Performs the undo.
        /// </summary>
        protected virtual void PerformUndo()
        {
            if (undoStack.Count == 0)
            {
                return;
            }

            redoStack.Push(CaptureCollectionMembership(SelectedMods));
            PerformRedoUndoOrdering(undoStack.Pop());
        }

        /// <summary>
        /// Recognizes the sort order.
        /// </summary>
        /// <param name="modCollection">The mod collection.</param>
        protected virtual void RecognizeSortOrder(IModCollection modCollection)
        {
            // modCollection sort order
            if (modCollection?.Mods?.Count() > 0 && Mods?.Count() > 0)
            {
                var mods = new List<IMod>();
                var colMods = modCollection.Mods.ToList();
                var colPaths = modCollection.ModPaths != null ? modCollection.ModPaths.ToList() : [];
                for (var i = 0; i < colMods.Count; i++)
                {
                    var item = colMods[i];
                    var mod = Mods.FirstOrDefault(p => p.DescriptorFile.Equals(item, StringComparison.OrdinalIgnoreCase));
                    if (mod == null && colMods.Count == colPaths.Count)
                    {
                        item = colPaths[i];
                        mod = Mods.FirstOrDefault(p => p.FullPath?.Equals(item, StringComparison.OrdinalIgnoreCase) == true);
                    }

                    if (mod != null)
                    {
                        mods.Add(mod);
                    }
                }

                if (mods.Count != 0)
                {
                    var ascending = mods.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).Select(p => p.DescriptorFile);
                    var descending = mods.OrderByDescending(p => p.Name, StringComparer.OrdinalIgnoreCase).Select(p => p.DescriptorFile);
                    if (ascending.SequenceEqual(modCollection.Mods))
                    {
                        ModNameSortOrder.SetSortOrder(SortOrder.Asc);
                    }
                    else if (descending.SequenceEqual(modCollection.Mods))
                    {
                        ModNameSortOrder.SetSortOrder(SortOrder.Desc);
                    }
                    else
                    {
                        ModNameSortOrder.SetSortOrder(SortOrder.None);
                    }
                }
            }
        }

        /// <summary>
        /// remove collection as an asynchronous operation.
        /// </summary>
        /// <param name="collectionName">Name of the collection.</param>
        /// <returns>System.Threading.Tasks.Task.</returns>
        protected async Task RemoveCollectionAsync(string collectionName)
        {
            var noti = new { CollectionName = collectionName };
            var title = interaction.GetText(LocalizationResources.Collection_Mods.Delete_Title);
            var header = interaction.GetText(LocalizationResources.Collection_Mods.Delete_Header);
            var message = IronyFormatter.Format(interaction.GetText(LocalizationResources.Collection_Mods.Delete_Message), noti);
            if (await interaction.PromptAsync(title, header, message, NotificationType.Info))
            {
                var id = interaction.BeginOperation();
                await TriggerOverlayAsync(id, true, interaction.GetText(LocalizationResources.Collection_Mods.Deleting_Message));
                var collection = modCollectionService.Get(collectionName);
                var deleteMergedMod = false;
                if (!string.IsNullOrWhiteSpace(collection?.MergedFolderName) && await modService.ModDirectoryExistsAsync(collection.MergedFolderName))
                {
                    deleteMergedMod = await interaction.PromptAsync(interaction.GetText(LocalizationResources.Collection_Mods.DeleteMerge.DeleteTitle),
                        interaction.GetText(LocalizationResources.Collection_Mods.DeleteMerge.DeleteHeader),
                        interaction.GetText(LocalizationResources.Collection_Mods.DeleteMerge.DeleteMessage), NotificationType.Info);
                }

                IDisposable compatibility;
                try
                {
                    compatibility = modPatchCollectionService.ProtectCollectionPatches(collectionName, mergedFolderName: deleteMergedMod ? collection!.MergedFolderName : null);
                }
                catch (PatchCompatibilityException)
                {
                    await TriggerOverlayAsync(id, false);
                    interaction.Notify(interaction.GetText(LocalizationResources.Compatibility.Title),
                        interaction.GetText(LocalizationResources.Compatibility.Patch), NotificationType.Error);
                    return;
                }
                using var protection = compatibility;
                if (modCollectionService.Delete(collectionName))
                {
                    modPatchCollectionService.InvalidatePatchModState(collectionName);
                    await Task.Run(async () =>
                    {
                        await modPatchCollectionService.CleanPatchCollectionAsync(collectionName).ConfigureAwait(false);
                        if (deleteMergedMod)
                        {
                            await modService.PurgeModDirectoryAsync(collection!.MergedFolderName).ConfigureAwait(false);
                        }
                    }).ConfigureAwait(false);
                    LoadModCollections();
                    if (deleteMergedMod)
                    {
                        NeedsModListRefresh = true;
                        var notificationTitle = interaction.GetText(LocalizationResources.Notifications.CollectionAndModDeleted.Title);
                        var notificationMessage = IronyFormatter.Format(interaction.GetText(LocalizationResources.Notifications.CollectionAndModDeleted.Message), noti);
                        interaction.Notify(notificationTitle, notificationMessage, NotificationType.Success);
                        NeedsModListRefresh = false;
                    }
                    else
                    {
                        var notificationTitle = interaction.GetText(LocalizationResources.Notifications.CollectionDeleted.Title);
                        var notificationMessage = IronyFormatter.Format(interaction.GetText(LocalizationResources.Notifications.CollectionDeleted.Message), noti);
                        interaction.Notify(notificationTitle, notificationMessage, NotificationType.Success);
                    }
                }

                await TriggerOverlayAsync(id, false);
            }
        }

        /// <summary>
        /// Saves the selected collection.
        /// </summary>
        /// <param name="explicitMembershipChange">The explicit membership change.</param>
        protected virtual void SaveSelectedCollection(bool explicitMembershipChange = false)
        {
            var game = gameService.GetSelected()?.Type ?? string.Empty;
            var collection = modCollectionService.Create();

            // Due to async nature ensure that the game and mods are from the same source before saving
            if (collection != null && SelectedModCollection != null && Mods != null && game.Equals(SelectedModCollection.Game) && activeGame != null && activeGame.Type.Equals(game))
            {
                if (Mods.Any() && !Mods.All(p => p.Game.Equals(game)))
                {
                    return;
                }

                collection.Game = game;
                collection.Name = SelectedModCollection.Name;
                var selectedMods = collectionModMembership.GetPersistedMembers(SelectedMods);
                collection.Mods = selectedMods.Select(p => p.DescriptorFile).ToList();
                collection.ModPaths = selectedMods.Select(p => p.FullPath).ToList();
                collection.IsSelected = true;
                collection.MergedFolderName = SelectedModCollection.MergedFolderName;
                collection.PatchModEnabled = SelectedModCollection.PatchModEnabled;
                AssignOptionalCollectionMetadata(collection);
                var saved = explicitMembershipChange
                    ? modCollectionService.SaveExplicitMembershipChange(collection)
                    : modCollectionService.Save(collection);
                if (saved)
                {
                    SelectedModCollection.Mods = collection.Mods.ToList();
                    SelectedModCollection.ModIds = collection.ModIds;
                    SelectedModCollection.ModNames = collection.ModNames;
                    SelectedModCollection.ModPaths = collection.ModPaths;
                }
            }
        }

        /// <summary>
        /// Saves the state.
        /// </summary>
        /// <param name="useOldModSelection">if set to <c>true</c> [use old mod selection].</param>
        protected virtual void SaveState(bool useOldModSelection = false)
        {
            if (!useOldModSelection)
            {
                savedSelectionContext = (activeGame?.Type, SelectedModCollection?.Name);
            }
            presentationCoordinator.Save(SelectedMod?.DescriptorFile, CollectionJumpOnPositionChange, useOldModSelection);
        }

        /// <summary>
        /// schedule to reorder queue as an asynchronous operation.
        /// </summary>
        /// <param name="mod">The mod.</param>
        /// <returns>System.Threading.Tasks.Task.</returns>
        protected virtual async Task ScheduleToReorderQueueAsync(IMod mod)
        {
            if (!reorderQueue.Contains(mod))
            {
                reorderQueue.Add(mod);
            }

            if (reorderToken != null)
            {
                await reorderToken.CancelAsync();
            }

            reorderToken = new CancellationTokenSource();
            await PerformModReorderAsync(false, reorderToken.Token);
        }

        /// <summary>
        /// Sets the automatic focus label.
        /// </summary>
        protected virtual void SetAutoFocusLabel()
        {
            var focusLabel = interaction.GetText(LocalizationResources.Collection_Mods.JumpOnDragAndDrop.Title);
            var focusState = interaction.GetText(CollectionJumpOnPositionChange ? LocalizationResources.Collection_Mods.JumpOnDragAndDrop.On : LocalizationResources.Collection_Mods.JumpOnDragAndDrop.Off);
            var label = IronyFormatter.Format(focusLabel, new { State = focusState });
            CollectionJumpOnPositionChangeLabel = label;
        }

        /// <summary>
        /// Sets the state of the selected mods.
        /// </summary>
        /// <param name="selectedMods">The selected mods.</param>
        /// <param name="canShutdownReorder">if set to <c>true</c> [can shutdown reorder].</param>
        /// <param name="ignoreStack">if set to <c>true</c> [ignore stack].</param>
        /// <param name="evaluatePatchState">if set to <c>true</c>, evaluates the filesystem-backed patch state.</param>
        protected virtual void SetSelectedModsState(IList<IMod> selectedMods, bool canShutdownReorder = true, bool ignoreStack = false,
            bool evaluatePatchState = true)
        {
            if (canShutdownReorder)
            {
                skipReorder = true;
            }

            var counter = 0;
            if (selectedMods != null)
            {
                foreach (var item in selectedMods)
                {
                    counter++;
                    item.Order = counter;
                }
            }

            SelectedMods = selectedMods;
            if (SelectedModCollection != null)
            {
                var oldMods = new List<IMod>();
                if (SelectedMods != null)
                {
                    oldMods.AddRange(SelectedMods);
                }

                var prevMods = modReconciliationCoordinator.GetPreviousCollectionMods(SelectedModCollection.Name);
                if (SelectedMods?.Count > 0 && (prevMods == null ||
                                                !(prevMods.Count() == SelectedMods.Count && !prevMods.Select(p => p.DescriptorFile).Except(SelectedMods.Select(p => p.DescriptorFile)).Any())
                                                || !prevMods.Select(p => p.DescriptorFile).SequenceEqual(SelectedMods.Select(p => p.DescriptorFile))))
                {
                    modPatchCollectionService.InvalidatePatchModState(SelectedModCollection.Name);
                }

                modReconciliationCoordinator.RecordCollectionMods(SelectedModCollection.Name, oldMods);
                if (!ignoreStack && !collectionModMembership.AreEquivalentInOrder(prevMods, selectedMods))
                {
                    undoStack.Push(CaptureCollectionMembership(prevMods));
                    redoStack.Clear();
                }
            }

            ModifyCollection.SelectedMods = selectedMods;
            if (evaluatePatchState)
            {
                HandleCollectionPatchStateAsync(SelectedModCollection?.Name).ConfigureAwait(false);
            }

            var order = 1;
            if (SelectedMods?.Count > 0)
            {
                order = SelectedMods.Count;
            }

            MaxOrder = order;
            if (canShutdownReorder)
            {
                skipReorder = false;
            }
        }

        /// <summary>
        /// Subscribes to mods.
        /// </summary>
        protected virtual void SubscribeToMods()
        {
            modSelectedChanged?.Dispose();
            modSelectedChanged = null;
            modOrderChanged?.Dispose();
            modOrderChanged = null;
            if (Mods != null && Disposables != null)
            {
                AllModsEnabled = AreAllRealModsEnabled();

                var sourceList = Mods.ToSourceList();
                var subscribedGame = activeGame;
                var subscribedMods = Mods;

                // SetMods reconciles existing state; only subsequent edits may request reorder/focus.
                modSelectedChanged = sourceList.Connect().WhenPropertyChanged(s => s.IsSelected, notifyOnInitialValue: false).Subscribe(s =>
                {
                    if (skipModCollectionSave || refreshInProgress)
                    {
                        return;
                    }

                    skipReorder = true;
                    if (!skipModCollectionSave && !refreshInProgress)
                    {
                        var needsSave = false;
                        var selectedMods = SelectedMods.ToList();
                        if (s.Value)
                        {
                            if (!selectedMods.Contains(s.Sender))
                            {
                                selectedMods.Add(s.Sender);
                                if (!string.IsNullOrWhiteSpace(SelectedModCollection?.Name))
                                {
                                    SaveState();
                                }

                                needsSave = true;
                            }
                        }
                        else
                        {
                            if (selectedMods.Contains(s.Sender))
                            {
                                selectedMods.Remove(s.Sender);
                                needsSave = true;
                            }
                        }

                        Dispatcher.UIThread.SafeInvoke(() =>
                        {
                            if (!ReferenceEquals(activeGame, subscribedGame) || !ReferenceEquals(Mods, subscribedMods))
                            {
                                return;
                            }

                            SetSelectedModsState(selectedMods, false);
                            if (!string.IsNullOrWhiteSpace(SelectedModCollection?.Name) && needsSave)
                            {
                                SaveSelectedCollection();
                            }

                            if (s.Sender != null)
                            {
                                InstantReorderSelectedItems(s.Sender, s.Sender.Order);
                            }

                            RecognizeSortOrder(SelectedModCollection);
                        });
                    }

                    AllModsEnabled = AreAllRealModsEnabled();
                    skipReorder = false;
                }).DisposeWith(Disposables);

                modOrderChanged = sourceList.Connect().WhenPropertyChanged(s => s.Order, notifyOnInitialValue: false).Where(s => s.Value > 0).Subscribe(s =>
                {
                    if (!refreshInProgress && !skipReorder)
                    {
                        ScheduleToReorderQueueAsync(s.Sender).ConfigureAwait(false);
                    }
                }).DisposeWith(Disposables);
            }
        }

        /// <summary>
        /// Ares all real mods enabled.
        /// </summary>
        /// <returns>bool.</returns>
        private bool AreAllRealModsEnabled()
        {
            var realMods = SelectedMods?.Where(p => !p.IsVirtual).ToList() ?? [];
            return realMods.Count != 0 && realMods.All(p => p.IsSelected);
        }

        /// <summary>
        /// Captures persisted collection membership without retaining mutable runtime mod proxies.
        /// </summary>
        /// <param name="mods">The collection members.</param>
        /// <returns>A scalar history snapshot.</returns>
        private CollectionMembershipHistorySnapshot CaptureCollectionMembership(IEnumerable<IMod> mods)
        {
            return new CollectionMembershipHistorySnapshot(mods);
        }

        /// <summary>
        /// Export mods as an asynchronous operation.
        /// </summary>
        /// <param name="fullMetadata">if set to <c>true</c> [full metadata].</param>
        /// <returns>A Task representing the asynchronous operation.</returns>
        private async Task ExportModsAsync(bool fullMetadata = false)
        {
            if (SelectedModCollection != null && SelectedMods.Any())
            {
                var sb = new StringBuilder();
                foreach (var item in SelectedMods)
                {
                    var entries = new List<string> { item.Name };
                    if (fullMetadata)
                    {
                        var version = item.Version;
                        if (!string.IsNullOrWhiteSpace(version))
                        {
                            entries.Add(version);
                        }

                        var url = modService.BuildModUrl(item);
                        if (!string.IsNullOrWhiteSpace(url))
                        {
                            entries.Add(url);
                        }
                    }

                    sb.AppendLine(string.Join(ClipboardSeparator, entries));
                }

                await interaction.CopyAsync(sb.ToString());
            }
        }

        /// <summary>
        /// Performs the redo undo ordering.
        /// </summary>
        /// <param name="membership">The ordered collection membership.</param>
        private void PerformRedoUndoOrdering(CollectionMembershipHistorySnapshot membership)
        {
            if (Mods != null && membership != null)
            {
                BeforeUndoRedo?.Invoke(this, EventArgs.Empty);
                skipModSelectionSave = true;
                skipModCollectionSave = true;
                reorderQueue.Clear();
                reorderToken?.Cancel();
                var collection = membership.CreateCollection(modCollectionService, SelectedModCollection);
                var mods = modService.ResolveCollectionMods(Mods, collection, SelectedMods).ToList();
                collectionModMembership.RestoreSelection(Mods, mods);

                SetSelectedModsState(mods, ignoreStack: true);
                if (!string.IsNullOrWhiteSpace(SelectedModCollection?.Name))
                {
                    SaveSelectedCollection();
                }

                SaveState();
                RecognizeSortOrder(SelectedModCollection);
                AllModsEnabled = AreAllRealModsEnabled();
                skipModSelectionSave = false;
                skipModCollectionSave = false;
                AfterUndoRedo?.Invoke(this, EventArgs.Empty);
            }
        }

        #endregion Methods

        #region Classes

        /// <summary>
        /// Represents one runtime-only, ordered collection membership state.
        /// </summary>
        private sealed class CollectionMembershipHistorySnapshot
        {
            #region Fields

            /// <summary>
            /// The members
            /// </summary>
            private readonly IReadOnlyList<Member> members;

            #endregion Fields

            #region Constructors

            /// <summary>
            /// Initializes a new instance of the <see cref="CollectionMembershipHistorySnapshot" /> class.
            /// </summary>
            /// <param name="mods">The collection members to capture.</param>
            public CollectionMembershipHistorySnapshot(IEnumerable<IMod> mods)
            {
                members = (mods ?? []).Select(p => new Member(p)).ToList();
            }

            #endregion Constructors

            #region Methods

            /// <summary>
            /// Creates a transient collection projection suitable for the canonical collection resolver.
            /// </summary>
            /// <param name="collectionService">The collection factory.</param>
            /// <param name="selectedCollection">The currently selected collection.</param>
            /// <returns>The persisted-membership projection.</returns>
            public IModCollection CreateCollection(IModCollectionService collectionService, IModCollection selectedCollection)
            {
                var collection = collectionService.Create();
                collection.Game = selectedCollection?.Game;
                collection.Name = selectedCollection?.Name;
                collection.Mods = members.Select(p => p.DescriptorFile).ToList();
                collection.ModPaths = members.Select(p => p.FullPath).ToList();
                collection.ModNames = members.Select(p => p.Name).ToList();
                collection.ModIds = members.Select(p => p.CreateSourceInfo()).ToList();
                return collection;
            }

            #endregion Methods

            #region Classes

            /// <summary>
            /// Holds the persisted scalar identity and metadata for one collection member.
            /// </summary>
            private sealed class Member
            {
                #region Fields

                /// <summary>
                /// The remote identifier
                /// </summary>
                private readonly long? remoteId;

                /// <summary>
                /// The source
                /// </summary>
                private readonly ModSource source;

                #endregion Fields

                #region Constructors

                /// <summary>
                /// Initializes a new instance of the <see cref="Member" /> class.
                /// </summary>
                /// <param name="mod">The mod to capture.</param>
                public Member(IMod mod)
                {
                    DescriptorFile = mod?.DescriptorFile ?? string.Empty;
                    FullPath = mod?.FullPath ?? string.Empty;
                    Name = mod?.Name ?? string.Empty;
                    remoteId = mod?.RemoteId;
                    source = mod?.Source ?? ModSource.Local;
                }

                #endregion Constructors

                #region Properties

                /// <summary>
                /// Gets the descriptor identity.
                /// </summary>
                /// <value>The descriptor file.</value>
                public string DescriptorFile { get; }

                /// <summary>
                /// Gets the persisted path.
                /// </summary>
                /// <value>The full path.</value>
                public string FullPath { get; }

                /// <summary>
                /// Gets the persisted display name.
                /// </summary>
                /// <value>The name.</value>
                public string Name { get; }

                #endregion Properties

                #region Methods

                /// <summary>
                /// Creates the persisted source metadata for this member.
                /// </summary>
                /// <returns>The source metadata.</returns>
                public IModCollectionSourceInfo CreateSourceInfo()
                {
                    var sourceInfo = DIResolver.Get<IModCollectionSourceInfo>();
                    switch (source)
                    {
                        case ModSource.Steam:
                            sourceInfo.SteamId = remoteId;
                            break;

                        case ModSource.Paradox:
                            sourceInfo.ParadoxId = remoteId;
                            break;
                    }

                    return sourceInfo;
                }

                #endregion Methods
            }

            #endregion Classes
        }

        /// <summary>
        /// Class OrderedMod.
        /// </summary>
        private class OrderedMod
        {
            #region Properties

            /// <summary>
            /// Gets or sets the mod.
            /// </summary>
            /// <value>The mod.</value>
            public IMod Mod { get; init; }

            /// <summary>
            /// Gets or sets the order.
            /// </summary>
            /// <value>The order.</value>
            public int Order { get; set; }

            #endregion Properties
        }

        #endregion Classes
    }
}
