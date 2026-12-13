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
    public interface IModCollectionService : IBaseService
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

        /// <summary>Read physical references without retaining a second membership graph.</summary>
        [GameStateSafetyExempt("Read-only profile metadata.")]
        IReadOnlyList<(string Game, string Name, string Id, string Patch, string Merge)> CollectionLinks();

        /// <summary>Commit one reviewed, detached catalog edit. The callback admits any staged physical effect.</summary>
        [GameStateSafetyExempt("Profile-only edits do not depend on discovery. Application separately gates physical work.")]
        IModCollection[] EditStoredCollections(string game, IReadOnlyList<(string Id, string Name, bool Selected)> expected,
            int index, string operation, string name, string newId, string newPatch, Action admit);

        #endregion Methods
    }
}
