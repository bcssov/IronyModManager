// ***********************************************************************
// Assembly         : IronyModManager.Models
// Author           : Mario
// Created          : 03-04-2020
//
// Last Modified By : Mario
// Last Modified On : 12-01-2022
// ***********************************************************************
// <copyright file="ModCollection.cs" company="Mario">
//     Mario
// </copyright>
// <summary></summary>
// ***********************************************************************
using System;
using IronyModManager.Shared;
using System.Collections.Generic;
using System.Linq;
using IronyModManager.Models.Common;

namespace IronyModManager.Models
{
    /// <summary>
    /// Class ModCollection.
    /// Implements the <see cref="IronyModManager.Models.Common.BaseModel" />
    /// Implements the <see cref="IronyModManager.Models.Common.IModCollection" />
    /// </summary>
    /// <seealso cref="IronyModManager.Models.Common.BaseModel" />
    /// <seealso cref="IronyModManager.Models.Common.IModCollection" />
    public class ModCollection : BaseModel, IModCollection
    {
        #region Constructors

        /// <summary>
        /// Initializes a new instance of the <see cref="ModCollection" /> class.
        /// </summary>
        public ModCollection()
        {
            CollectionId = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
            PatchDirectoryName = CollectionPatch.Prefix + SequentialGuidGenerator.Shared.Next().ToString("N");
        }

        #endregion Constructors

        #region Properties

        /// <summary>
        /// Gets or sets the game.
        /// </summary>
        /// <value>The game.</value>
        public virtual string Game { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether this instance is selected.
        /// </summary>
        /// <value><c>true</c> if this instance is selected; otherwise, <c>false</c>.</value>
        public virtual bool IsSelected { get; set; }

        /// <summary>
        /// Gets or sets the name of the merged folder.
        /// </summary>
        /// <value>The name of the merged folder.</value>
        public virtual string MergedFolderName { get; set; }

        /// <summary>Stable v2 catalog identity. Null on legacy rows until their first lifecycle edit.</summary>
        public virtual string CollectionId { get; set; }

        public virtual Guid OwnershipId { get; set; } = SequentialGuidGenerator.Shared.Next();

        public virtual string OwnershipRoot { get; set; }

        /// <summary>Single physical patch leaf, independent of display name and Apply preference.</summary>
        public virtual string PatchDirectoryName { get; set; }

        public virtual List<StoredMember> Members { get; set; } = [];

        // Compatibility views for existing services and external archive inputs only.
        // Never reconstruct one field from the length of another.
        private void Assign<T>(MemberFields bit, IEnumerable<T> values, Action<StoredMember, T> set)
        {
            var index = 0;
            foreach (var value in values ?? [])
            {
                if (index == Members.Count) Members.Add(new StoredMember());
                var slot = Members[index++];
                slot.Fields |= bit;
                set(slot, value);
            }
            for (; index < Members.Count; index++)
            {
                Members[index].Fields &= ~bit;
                set(Members[index], default);
            }
            while (Members.Count > 0 && Members[^1].Fields == MemberFields.None) Members.RemoveAt(Members.Count - 1);
        }

        /// <summary>
        /// Gets or sets the mod ids.
        /// </summary>
        /// <value>The mod ids.</value>
        public virtual IEnumerable<IModCollectionSourceInfo> ModIds
        {
            get => Members.TakeWhile(m => (m.Fields & MemberFields.Source) != 0).Select(m => m.Source);
            set => Assign(MemberFields.Source, value, (m, item) => m.Source = item);
        }


        /// <summary>
        /// Gets or sets the mod names.
        /// </summary>
        /// <value>The mod names.</value>
        public virtual IEnumerable<string> ModNames
        {
            get => Members.TakeWhile(m => (m.Fields & MemberFields.Name) != 0).Select(m => m.Name);
            set => Assign(MemberFields.Name, value, (m, item) => m.Name = item);
        }


        /// <summary>
        /// Gets or sets the mod paths.
        /// </summary>
        /// <value>The mod paths.</value>
        public virtual IEnumerable<string> ModPaths
        {
            get => Members.TakeWhile(m => (m.Fields & MemberFields.Path) != 0).Select(m => m.Path);
            set => Assign(MemberFields.Path, value, (m, item) => m.Path = item);
        }


        /// <summary>
        /// Gets or sets the mods.
        /// </summary>
        /// <value>The mods.</value>
        public virtual IEnumerable<string> Mods
        {
            get => Members.TakeWhile(m => (m.Fields & MemberFields.Descriptor) != 0).Select(m => m.Descriptor);
            set => Assign(MemberFields.Descriptor, value, (m, item) => m.Descriptor = item);
        }


        /// <summary>
        /// Gets or sets the name.
        /// </summary>
        /// <value>The name.</value>
        public virtual string Name { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether [patch mod enabled].
        /// </summary>
        /// <value><c>true</c> if [patch mod enabled]; otherwise, <c>false</c>.</value>
        public bool PatchModEnabled { get; set; } = true;

        #endregion Properties

        #region Methods

        /// <summary>
        /// Determines whether the specified term is match.
        /// </summary>
        /// <param name="term">The term.</param>
        /// <returns><c>true</c> if the specified term is match; otherwise, <c>false</c>.</returns>
        public bool IsMatch(string term)
        {
            if (string.IsNullOrWhiteSpace(Name))
            {
                return false;
            }
            term ??= string.Empty;
            return Name.StartsWith(term, StringComparison.OrdinalIgnoreCase);
        }

        #endregion Methods
    }
}
