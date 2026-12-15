// ***********************************************************************
// Assembly         : IronyModManager.Storage.Common
// Author           : Mario
// Created          : 01-11-2020
//
// Last Modified By : Mario
// Last Modified On : 03-16-2021
// ***********************************************************************
// <copyright file="IDatabase.cs" company="Mario">
//     Mario
// </copyright>
// <summary></summary>
// ***********************************************************************
using System;
using System.Collections.Generic;
using IronyModManager.Models.Common;
using IronyModManager.Shared;

namespace IronyModManager.Storage.Common
{
    /// <summary>
    /// Interface IDatabase
    /// Implements the <see cref="IronyModManager.Shared.IPropertyChangedModel" />
    /// </summary>
    /// <seealso cref="IronyModManager.Shared.IPropertyChangedModel" />
    public interface IDatabase : IPropertyChangedModel
    {
        #region Properties

        /// <summary>
        /// Gets or sets the state of the application.
        /// </summary>
        /// <value>The state of the application.</value>
        IAppState AppState { get; set; }

        /// <summary>
        /// Gets or sets the games.
        /// </summary>
        /// <value>The games.</value>
        IList<IGameType> Games { get; set; }

        /// <summary>
        /// Gets or sets the game settings.
        /// </summary>
        /// <value>The game settings.</value>
        IEnumerable<IGameSettings> GameSettings { get; set; }

        /// <summary>
        /// Gets or sets the mod collection.
        /// </summary>
        /// <value>The mod collection.</value>
        IEnumerable<IModCollection> ModCollection { get; set; }

        /// <summary>
        /// Gets or sets Irony-local mod display-name preferences.
        /// </summary>
        void PublishWorking(IEnumerable<IModCollection> rows, IEnumerable<IModAlias> aliases);

        IEnumerable<IModAlias> ModAliases { get; set; }

        /// <summary>
        /// Gets or sets the notification position.
        /// </summary>
        /// <value>The notification position.</value>
        IList<INotificationPositionType> NotificationPosition { get; set; }

        /// <summary>
        /// Gets or sets the preferences.
        /// </summary>
        /// <value>The preferences.</value>
        IPreferences Preferences { get; set; }

        /// <summary>
        /// Gets or sets the themes.
        /// </summary>
        /// <value>The themes.</value>
        IList<IThemeType> Themes { get; set; }

        /// <summary>
        /// Gets or sets the state of the window.
        /// </summary>
        /// <value>The state of the window.</value>
        IWindowState WindowState { get; set; }

        #endregion Properties
    }
}
