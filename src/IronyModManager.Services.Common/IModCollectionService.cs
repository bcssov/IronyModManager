// ***********************************************************************
// Assembly         : IronyModManager.Services.Common
// Author           : Mario
// Created          : 03-04-2020
//
// Last Modified By : Mario
// Last Modified On : 11-16-2021
// ***********************************************************************
// <copyright file="IModCollectionService.cs" company="Mario">
//     Mario
// </copyright>
// <summary></summary>
// ***********************************************************************
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using IronyModManager.Models.Common;

namespace IronyModManager.Services.Common
{
    /// <summary>
    /// Interface IModCollectionService
    /// Implements the <see cref="IronyModManager.Services.Common.IBaseService" />
    /// </summary>
    /// <seealso cref="IronyModManager.Services.Common.IBaseService" />
    [GameStateSafetyContract]
    public interface IModCollectionService : IBaseService, ICollectionFileService
    {
        #region Methods

        /// <summary>
        /// Creates this instance.
        /// </summary>
        /// <returns>IModCollection.</returns>
        [GameStateSafetyExempt("Creates an in-memory collection model.")]
        IModCollection Create();

        /// <summary>
        /// Deletes the specified name.
        /// </summary>
        /// <param name="name">The name.</param>
        /// <returns><c>true</c> if XXXX, <c>false</c> otherwise.</returns>
        [GameStateSafetyExempt("Explicit collection metadata deletion remains available while locked.")]
        bool Delete(string name);

        /// <summary>
        /// Existses the specified name.
        /// </summary>
        /// <param name="name">The name.</param>
        /// <returns><c>true</c> if XXXX, <c>false</c> otherwise.</returns>
        [GameStateSafetyExempt("Reads persisted collection metadata.")]
        bool Exists(string name);

        /// <summary>
        /// Exports the asynchronous.
        /// </summary>
        /// <param name="file">The file.</param>
        /// <param name="modCollection">The mod collection.</param>
        /// <param name="exportOrderOnly">if set to <c>true</c> [export order only].</param>
        /// <param name="exportMods">if set to <c>true</c> [export mods].</param>
        /// <returns>Task&lt;System.Boolean&gt;.</returns>
        [GameStateSafetyExempt("Safety is conditional on file-backed export arguments.")]
        Task<bool> ExportAsync(string file, IModCollection modCollection, bool exportOrderOnly = false, bool exportMods = false);

        /// <summary>
        /// Exports the hash report asynchronous.
        /// </summary>
        /// <param name="mods">The mods.</param>
        /// <param name="path">The path.</param>
        /// <returns>Task&lt;System.Boolean&gt;.</returns>
        [GameStateSafetyExempt("Uses established report-export semantics.")]
        Task<bool> ExportHashReportAsync(IEnumerable<IMod> mods, string path);

        /// <summary>
        /// Exports the paradox launcher202110 json asynchronous.
        /// </summary>
        /// <param name="file">The file.</param>
        /// <param name="modCollection">The mod collection.</param>
        /// <returns>Task&lt;System.Boolean&gt;.</returns>
        [GameStateSafetyExempt("Exports collection metadata only.")]
        Task<bool> ExportParadoxLauncher202110JsonAsync(string file, IModCollection modCollection);

        /// <summary>
        /// Exports the paradox launcher json asynchronous.
        /// </summary>
        /// <param name="file">The file.</param>
        /// <param name="modCollection">The mod collection.</param>
        /// <returns>Task&lt;System.Boolean&gt;.</returns>
        [GameStateSafetyExempt("Exports collection metadata only.")]
        Task<bool> ExportParadoxLauncherJsonAsync(string file, IModCollection modCollection);

        /// <summary>
        /// Gets the specified name.
        /// </summary>
        /// <param name="name">The name.</param>
        /// <returns>IModCollection.</returns>
        [GameStateSafetyExempt("Reads persisted collection metadata.")]
        IModCollection Get(string name);

        /// <summary>
        /// Gets the names.
        /// </summary>
        /// <returns>IDictionary&lt;System.String, System.Boolean&gt;.</returns>
        [GameStateSafetyExempt("Reads persisted collection metadata.")]
        IEnumerable<IModCollection> GetAll();

        /// <summary>
        /// Gets the imported collection details asynchronous.
        /// </summary>
        /// <param name="file">The file.</param>
        /// <returns>Task&lt;IModCollection&gt;.</returns>
        [GameStateSafetyExempt("Uses import-specific validation and result semantics.")]
        Task<IModCollection> GetImportedCollectionDetailsAsync(string file);

        /// <summary>
        /// Imports the asynchronous.
        /// </summary>
        /// <param name="file">The file.</param>
        /// <returns>Task&lt;IModCollection&gt;.</returns>
        [GameStateSafetyExempt("Uses import-specific validation and result semantics.")]
        Task<IModCollection> ImportAsync(string file);

        [GameStateSafetyExempt("Inspects an archive and resolves its target without modifying game state.")]
        Task<NativeCollectionImportReview> ReviewNativeImportAsync(string file);

        [GameStateSafetyExempt("Checks both selected and actual destination game before filesystem changes.")]
        Task<IModCollection> ImportReviewedAsync(string file, NativeCollectionImportReview reviewed, Func<IModCollection, Task> completeImport = null);

        /// <summary>
        /// Imports the hash report asynchronous.
        /// </summary>
        /// <param name="mods">The mods.</param>
        /// <param name="hashReports">The hash reports.</param>
        /// <returns>Task&lt;IEnumerable&lt;IHashReport&gt;&gt;.</returns>
        [GameStateSafetyExempt("Uses report-import matching semantics.")]
        Task<IEnumerable<IHashReport>> ImportHashReportAsync(IEnumerable<IMod> mods, IReadOnlyCollection<IHashReport> hashReports);

        /// <summary>
        /// Imports the paradox asynchronous.
        /// </summary>
        /// <returns>Task&lt;IModCollection&gt;.</returns>
        [GameStateSafetyExempt("Uses import-specific validation and result semantics.")]
        Task<IModCollection> ImportParadoxAsync();

        /// <summary>
        /// Imports the paradox launcher asynchronous.
        /// </summary>
        /// <returns>Task&lt;IModCollection&gt;.</returns>
        [GameStateSafetyExempt("Uses import-specific validation and result semantics.")]
        Task<IModCollection> ImportParadoxLauncherAsync();

        /// <summary>
        /// Imports the paradox launcher beta asynchronous.
        /// </summary>
        /// <returns>Task&lt;IModCollection&gt;.</returns>
        [GameStateSafetyExempt("Uses import-specific validation and result semantics.")]
        Task<IModCollection> ImportParadoxLauncherBetaAsync();

        /// <summary>
        /// Imports the paradox launcher json asynchronous.
        /// </summary>
        /// <param name="file">The file.</param>
        /// <returns>Task&lt;IModCollection&gt;.</returns>
        [GameStateSafetyExempt("Uses import-specific validation and result semantics.")]
        Task<IModCollection> ImportParadoxLauncherJsonAsync(string file);

        /// <summary>
        /// Imports the paradoxos asynchronous.
        /// </summary>
        /// <param name="file">The file.</param>
        /// <returns>Task&lt;IModCollection&gt;.</returns>
        [GameStateSafetyExempt("Uses import-specific validation and result semantics.")]
        Task<IModCollection> ImportParadoxosAsync(string file);

        /// <summary>
        /// Saves the specified collection.
        /// </summary>
        /// <param name="collection">The collection.</param>
        /// <returns><c>true</c> if XXXX, <c>false</c> otherwise.</returns>
        [GameStateSafetyExempt("Uses a local persistence guard and method-specific validation.")]
        bool Save(IModCollection collection);

        /// <summary>
        /// Saves an explicit user-authored collection membership change.
        /// </summary>
        /// <param name="collection">The collection.</param>
        /// <returns><c>true</c> if the collection was saved; otherwise, <c>false</c>.</returns>
        [GameStateSafetyExempt("Explicit collection membership changes remain available while locked.")]
        bool SaveExplicitMembershipChange(IModCollection collection);

        /// <summary>Persist only the active flags of a reviewed game catalog.</summary>
        [GameStateSafetyExempt("Explicit profile selection never derives membership from discovery or modifies game state.")]
        bool SelectStoredCollection(string game, IReadOnlyList<(string Id, string Name, bool Selected)> expected, int target, Action beginCommit);

        /// <summary>Reconcile a pending physical edit under the original safety and ownership checks.</summary>
        [GameStateSafetyExempt("Recovery verifies the original game and safety state before touching a patch.")]
        void RecoverCollectionWork(string profile);

        /// <summary>
        /// Update the stored folder identity of patches whose data folder was moved or restored. Exact ownership proof only.
        /// </summary>
        /// <returns><c>true</c> if the profile changed.</returns>
        [GameStateSafetyExempt("Runs after an authoritative scan and checks the lock and ownership itself.")]
        bool AcceptMovedPatches(IGame game, string profile, GameStateLockInfo revalidationLock = null);

        /// <summary>
        /// Link a patch folder that is on the disk again with the collection that stores its name and has no owner.
        /// </summary>
        /// <param name="id">One collection, or null for all collections of the game.</param>
        /// <returns>One answer for each such folder. An empty array when there is none.</returns>
        [GameStateSafetyExempt("Checks the lock, the marker and the ownership itself, again right before the write.")]
        ReturnedPatch[] LinkReturnedPatches(IGame game, string profile, string id = null, GameStateLockInfo revalidationLock = null);

        /// <summary>Whether the patch folder of this collection exists and holds files. The folder is not verified.</summary>
        [GameStateSafetyExempt("Reads only whether a folder exists.")]
        bool PatchExists(IGame game, IModCollection row);

        /// <summary>The patches of deleted collections that the user kept, for all games. The newest is first.</summary>
        [GameStateSafetyExempt("Reads the history and whether the folders exist.")]
        KeptPatch[] GetKeptPatches(string profile);

        /// <summary>How many patches of deleted collections are kept, or -1 when the history cannot be read.</summary>
        [GameStateSafetyExempt("Reads only the history.")]
        int CountKeptPatches(string profile);

        /// <summary>The kept patches that have the name of this collection. Empty when it has a patch of its own.</summary>
        [GameStateSafetyExempt("Checks the lock itself and changes nothing.")]
        KeptPatch[] FindKeptPatches(IGame game, string profile, string id);

        /// <summary>Give a kept patch to a collection with its name. The mods and their order stay.</summary>
        [GameStateSafetyExempt("Checks the lock and the ownership itself, again right before the write.")]
        CollectionEditOutcome LinkKeptPatch(IGame game, string profile, string id, string kept, bool diagnosticRoot,
            Func<bool> isCurrent, Action beginCommit);

        /// <summary>Delete a kept patch for good. A folder that is not proven to be the kept one stays.</summary>
        /// <param name="state">What the user saw about the folder.</param>
        [GameStateSafetyExempt("Checks the lock of the game of the patch and the ownership itself.")]
        CollectionEditOutcome DeleteKeptPatch(string profile, string kept, string state, Action beginCommit);

        /// <summary>Finish what a crash left between the history, the profile and the folders of this game.</summary>
        [GameStateSafetyExempt("Checks the lock and the ownership itself.")]
        void SettleKeptPatches(IGame game, string profile);

        /// <summary>Commit one reviewed edit, including any associated patch work.</summary>
        [GameStateSafetyExempt("Profile-only edits do not depend on discovery. The service gates physical work separately.")]
        CollectionEditOutcome EditStoredCollections(IGame game, IReadOnlyList<(string Id, string Name, bool Selected)> expected,
            int index, string operation, string name, string profile, bool diagnosticRoot, Func<bool> isCurrent,
            Action beginCommit, CancellationToken token);

        [GameStateSafetyExempt("Builds detached member metadata without editing a collection.")]
        StoredMember CreateMember(IMod mod, MemberFields fields);

        [GameStateSafetyExempt("Explicit membership uses the selected game lock before planning and at admission.")]
        CollectionEditOutcome ChangeMembership(IModCollection reviewed, IReadOnlyList<(IMod Mod, bool Included)> additions,
            IReadOnlyList<int> positions, Func<bool> isCurrent, Action beginCommit, CancellationToken token, int? destination = null,
            IReadOnlyList<string> names = null, bool descending = false,
            IReadOnlyList<StoredMember> restore = null, bool filterWide = false, IWorkingCollections working = null, IModCollection[] snapshot = null);

        [GameStateSafetyExempt("Checkpoints only publish previously admitted revisions.")]
        IWorkingCollections WorkingCollections(string profile, bool recover);

        #endregion Methods
    }

    /// <summary>A patch folder that is on the disk again. Root is set when it is linked, otherwise Reason says why not.</summary>
    public sealed record ReturnedPatch([property: System.Text.Json.Serialization.JsonIgnore] string Id, string Name,
        [property: System.Text.Json.Serialization.JsonIgnore] string Root,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string Reason = null,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string Detail = null)
    {
        /// <summary>Tells the same answer from a new one.</summary>
        public Guid Note { get; init; }
    }

    /// <summary>The patch of a deleted collection. Folder is found, missing, earlier, foreign or unknown.
    /// Path names a folder that Irony neither uses nor deletes.</summary>
    public sealed record KeptPatch(string Id, string Name, string Game, DateTime Deleted, string Folder,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string Path = null);

    public sealed record CollectionEditOutcome(string Status, IModCollection[] Rows = null, string CreatedId = null, bool RecoveryRequired = false,
        string Reason = null, string Detail = null);
}
