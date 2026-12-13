// ***********************************************************************
// Assembly         : IronyModManager.Storage
// Author           : Mario
// Created          : 01-11-2020
//
// Last Modified By : Mario
// Last Modified On : 03-16-2021
// ***********************************************************************
// <copyright file="MappingProfile.cs" company="Mario">
//     Mario
// </copyright>
// <summary></summary>
// ***********************************************************************

using System;
using System.Collections.Generic;
using IronyModManager.Models.Common;
using IronyModManager.Shared;
using IronyModManager.Storage.Common;

namespace IronyModManager.Storage
{
    /// <summary>
    /// Class MappingProfile.
    /// Implements the <see cref="IronyModManager.Shared.BaseMappingProfile" />
    /// </summary>
    /// <seealso cref="IronyModManager.Shared.BaseMappingProfile" />
    [ExcludeFromCoverage("Mapping profile shouldn't be tested.")]
    public class MappingProfile : BaseMappingProfile
    {
        #region Constructors

        /// <summary>
        /// Initializes a new instance of the <see cref="MappingProfile" /> class.
        /// </summary>
        public MappingProfile()
        {
            CreateMap<IThemeType, ThemeType>().ReverseMap();
            CreateMap<IDatabase, Database>().ReverseMap();
            CreateMap<IGameType, GameType>().ReverseMap();
            CreateMap<IGameType, IGameType>().ReverseMap();
            CreateMap<IThemeType, IThemeType>().ReverseMap();
            CreateMap<StoredMember, StoredMember>().ConvertUsing((slot, _, context) => new StoredMember
            {
                Fields = slot.Fields, Descriptor = slot.Descriptor, Name = slot.Name, Path = slot.Path,
                Source = slot.Source == null ? null : context.Mapper.Map<IModCollectionSourceInfo>(slot.Source)
            });
            CreateMap<IModCollection, IModCollection>()
                .ForMember(c => c.Mods, opt => opt.Ignore())
                .ForMember(c => c.ModNames, opt => opt.Ignore())
                .ForMember(c => c.ModPaths, opt => opt.Ignore())
                .ForMember(c => c.ModIds, opt => opt.Ignore());
            CreateMap<IModCollectionSourceInfo, IModCollectionSourceInfo>();
            CreateMap<IModAlias, IModAlias>().ReverseMap();
            CreateMap<IPreferences, IPreferences>().ReverseMap();
            CreateMap<IWindowState, IWindowState>().ReverseMap();
            CreateMap<IAppState, IAppState>().ReverseMap();
            CreateMap<IGameSettings, IGameSettings>().ReverseMap();
            CreateMap<IUpdateSettings, IUpdateSettings>().ReverseMap();
            CreateMap<INotificationPositionType, NotificationPositionType>().ReverseMap();
            CreateMap<INotificationPositionType, INotificationPosition>().ReverseMap();
        }

        #endregion Constructors
    }
}
