// ***********************************************************************
// Assembly         : IronyModManager.IO
// Author           : Mario
// Created          : 02-14-2021
//
// Last Modified By : Mario
// Last Modified On : 12-02-2025
// ***********************************************************************
// <copyright file="DLCExporter.cs" company="Mario">
//     Mario
// </copyright>
// <summary></summary>
// ***********************************************************************

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using IronyModManager.IO.Common.DLC;
using IronyModManager.IO.Mods.Exporter;
using IronyModManager.Shared;
using IronyModManager.Shared.Models;

namespace IronyModManager.IO.DLC
{
    /// <summary>
    /// Class DLCExporter.
    /// Implements the <see cref="IronyModManager.IO.Common.DLC.IDLCExporter" />
    /// </summary>
    /// <seealso cref="IronyModManager.IO.Common.DLC.IDLCExporter" />
    [ExcludeFromCoverage("Skipping testing IO logic.")]
    public partial class DLCExporter : IDLCExporter
    {
        #region Fields

        /// <summary>
        /// The json exporter
        /// </summary>
        private readonly JsonExporter jsonExporter;

        /// <summary>
        /// The logger
        /// </summary>
        private readonly ILogger logger;

        #endregion Fields

        #region Constructors

        /// <summary>
        /// Initializes a new instance of the <see cref="DLCExporter" /> class.
        /// </summary>
        /// <param name="logger">The logger.</param>
        public DLCExporter(ILogger logger)
        {
            this.logger = logger;
            jsonExporter = new JsonExporter();
        }

        #endregion Constructors

        #region Methods

        /// <summary>
        /// Exports the DLC asynchronous.
        /// </summary>
        /// <param name="parameters">The parameters.</param>
        /// <returns>Task&lt;System.Boolean&gt;.</returns>
        /// <exception cref="System.ArgumentException">Invalid descriptor type.</exception>
        public Task<bool> ExportDLCAsync(DLCParameters parameters)
        {
            return parameters.DescriptorType == Common.DescriptorType.None ? throw new ArgumentException("Invalid descriptor type.") : jsonExporter.ExportDLCAsync(parameters);
        }

        /// <summary>
        /// Gets the disabled DLC asynchronous.
        /// </summary>
        /// <param name="parameters">The parameters.</param>
        /// <returns>Task&lt;IReadOnlyCollection&lt;IDLCObject&gt;&gt;.</returns>
        /// <exception cref="System.ArgumentException">Invalid descriptor type.</exception>
        public Task<IReadOnlyCollection<IDLCObject>> GetDisabledDLCAsync(DLCParameters parameters)
        {
            return parameters.DescriptorType == Common.DescriptorType.None ? throw new ArgumentException("Invalid descriptor type.") : jsonExporter.GetDisabledDLCAsync(parameters);
        }

        #endregion Methods
    }
}
