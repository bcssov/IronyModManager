// ***********************************************************************
// Assembly         : IronyModManager.Storage.Common
// Author           : Mario
// Created          : 01-11-2020
//
// Last Modified By : Mario
// Last Modified On : 05-27-2021
// ***********************************************************************
// <copyright file="IStorageProvider.cs" company="Mario">
//     Mario
// </copyright>
// <summary></summary>
// ***********************************************************************
using System;
using System.Collections.Generic;
using IronyModManager.Models.Common;

namespace IronyModManager.Storage.Common
{
    /// <summary>
    /// Interface IStorageProvider
    /// </summary>
    /// <remarks>
    /// V2 profile getters return detached drafts. A successful Set commits one replacement
    /// or confirms an unchanged value. A write exception leaves the previous value in place.
    /// Separate setters are separate commits, even when called by one service operation.
    /// </remarks>
    public interface IStorageProvider
    {
        ICollectionCheckpoint OpenCheckpoint(string profile);

        ISourceInventory OpenInventory(string profile, string key, AchievementCompatibilitySchema rules);

        byte[] ReadCatalog(string profile, string key);
        void WriteCatalog(string profile, string key, byte[] payload);
        #region Methods

        /// <summary>
        /// Gets the state of the application.
        /// </summary>
        /// <returns>IAppState.</returns>
        IAppState GetAppState();

        /// <summary>
        /// Gets the games.
        /// </summary>
        /// <returns>IEnumerable&lt;IGameType&gt;.</returns>
        IEnumerable<IGameType> GetGames();

        /// <summary>
        /// Gets the game settings.
        /// </summary>
        /// <returns>IEnumerable&lt;IGameSettings&gt;.</returns>
        IEnumerable<IGameSettings> GetGameSettings();

        /// <summary>
        /// Gets the mod collections.
        /// </summary>
        /// <returns>IEnumerable&lt;IModCollection&gt;.</returns>
        IEnumerable<IModCollection> GetModCollections();

        IReadOnlyList<(string Game, string Name, string Id, string Patch, string Merge)> CollectionLinks();

        /// <summary>
        /// Gets Irony-local mod display-name preferences.
        /// </summary>
        IEnumerable<IModAlias> GetModAliases();

        /// <summary>
        /// Gets the notification positions.
        /// </summary>
        /// <returns>IEnumerable&lt;INotificationPositionType&gt;.</returns>
        IEnumerable<INotificationPositionType> GetNotificationPositions();

        /// <summary>
        /// Gets the preferences.
        /// </summary>
        /// <returns>IPreferences.</returns>
        IPreferences GetPreferences();

        /// <summary>
        /// Gets the root storage path.
        /// </summary>
        /// <returns>System.String.</returns>
        string GetRootStoragePath();

        /// <summary>
        /// Gets the themes.
        /// </summary>
        /// <returns>IEnumerable&lt;IThemeType&gt;.</returns>
        IEnumerable<IThemeType> GetThemes();

        /// <summary>
        /// Gets the state of the window.
        /// </summary>
        /// <returns>IWindowState.</returns>
        IWindowState GetWindowState();

        /// <summary>
        /// Registers the game.
        /// </summary>
        /// <param name="gameType">Type of the game.</param>
        /// <returns><c>true</c> if XXXX, <c>false</c> otherwise.</returns>
        bool RegisterGame(IGameType gameType);

        /// <summary>
        /// Registers the notification position.
        /// </summary>
        /// <param name="notificationPosition">The notification position.</param>
        /// <returns><c>true</c> if XXXX, <c>false</c> otherwise.</returns>
        bool RegisterNotificationPosition(INotificationPositionType notificationPosition);

        /// <summary>
        /// Registers the theme.
        /// </summary>
        /// <param name="name">The name.</param>
        /// <param name="isDefault">if set to <c>true</c> [is default].</param>
        /// <returns><c>true</c> if XXXX, <c>false</c> otherwise.</returns>
        bool RegisterTheme(string name, bool isDefault = false);

        /// <summary>
        /// Sets the state of the application.
        /// </summary>
        /// <param name="appState">State of the application.</param>
        /// <returns><c>true</c> if XXXX, <c>false</c> otherwise.</returns>
        bool SetAppState(IAppState appState);

        /// <summary>
        /// Sets the game settings.
        /// </summary>
        /// <param name="gameSettings">The game settings.</param>
        /// <returns><c>true</c> if XXXX, <c>false</c> otherwise.</returns>
        bool SetGameSettings(IEnumerable<IGameSettings> gameSettings);

        /// <summary>
        /// Sets the mod collections.
        /// </summary>
        /// <param name="modCollections">The mod collections.</param>
        /// <returns><c>true</c> if XXXX, <c>false</c> otherwise.</returns>
        bool SetModCollections(IEnumerable<IModCollection> modCollections);

        void PublishImportedCollections(IEnumerable<IModCollection> rows);

        /// <summary>
        /// Sets Irony-local mod display-name preferences.
        /// </summary>
        bool SetModAliases(IEnumerable<IModAlias> modAliases);

        /// <summary>
        /// Sets the preferences.
        /// </summary>
        /// <param name="preferences">The preferences.</param>
        /// <returns><c>true</c> if XXXX, <c>false</c> otherwise.</returns>
        bool SetPreferences(IPreferences preferences);

        /// <summary>
        /// Sets the state of the window.
        /// </summary>
        /// <param name="state">The state.</param>
        /// <returns><c>true</c> if XXXX, <c>false</c> otherwise.</returns>
        bool SetWindowState(IWindowState state);

        #endregion Methods
    }
}
