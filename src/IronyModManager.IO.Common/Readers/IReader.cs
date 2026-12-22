
// ***********************************************************************
// Assembly         : IronyModManager.IO.Common
// Author           : Mario
// Created          : 02-23-2020
//
// Last Modified By : Mario
// Last Modified On : 06-10-2023
// ***********************************************************************
// <copyright file="IReader.cs" company="Mario">
//     Mario
// </copyright>
// <summary></summary>
// ***********************************************************************
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;

namespace IronyModManager.IO.Common.Readers
{

    /// <summary>
    /// Interface IReader
    /// </summary>
    public interface IReader
    {
        #region Methods

        PhysicalSource ProbeSource(string path);

        /// <summary>
        /// Observes a mod that is only read. A working link is reported as its target; a broken one stays unsafe.
        /// Paths that are written use <see cref="ProbeSource" />, which refuses every link.
        /// </summary>
        PhysicalSource ProbeModSource(string path);

        IReadOnlyList<IFileInfo> DescriptorInventory(string path);

        /// <summary>
        /// Finds mod folders by their metadata file, at most two levels below a root. Any entry
        /// that cannot be classified or read throws; it is never reported as an absent mod.
        /// </summary>
        IReadOnlyList<MetadataFolder> MetadataInventory(string root, string metadata, System.Threading.CancellationToken token);

        /// <summary>
        /// Reads one folder's metadata file. Returns null only when the file is verifiably absent.
        /// </summary>
        IFileInfo ReadMetadata(string folder, string metadata);

        IReadOnlyList<ContentDigest> HashContent(string path, string[] prefixes, bool patch, System.Threading.CancellationToken token);
        string[] Inventory(string path, System.Threading.CancellationToken token);


        /// <summary>
        /// Gets the file information.
        /// </summary>
        /// <param name="rootPath">The root path.</param>
        /// <param name="file">The file.</param>
        /// <returns>IFileInfo.</returns>
        IFileInfo GetFileInfo(string rootPath, string file);

        /// <summary>
        /// Gets the files.
        /// </summary>
        /// <param name="path">The path.</param>
        /// <returns>IEnumerable&lt;System.String&gt;.</returns>
        IEnumerable<string> GetFiles(string path);

        /// <summary>
        /// Gets the image stream asynchronous.
        /// </summary>
        /// <param name="rootPath">The root path.</param>
        /// <param name="file">The file.</param>
        /// <returns>Task&lt;MemoryStream&gt;.</returns>
        Task<MemoryStream> GetImageStreamAsync(string rootPath, string file);

        /// <summary>
        /// Gets the stream.
        /// </summary>
        /// <param name="rootPath">The root path.</param>
        /// <param name="file">The file.</param>
        /// <returns>Stream.</returns>
        Stream GetStream(string rootPath, string file);

        /// <summary>
        /// Gets the total size.
        /// </summary>
        /// <param name="path">The path.</param>
        /// <param name="extensions">The extensions.</param>
        /// <returns>System.Int64.</returns>
        long GetTotalSize(string path, string[] extensions = null);

        /// <summary>
        /// Reads the specified path.
        /// </summary>
        /// <param name="path">The path.</param>
        /// <param name="allowedPaths">The allowed paths.</param>
        /// <param name="searchSubFolders">if set to <c>true</c> [search sub folders].</param>
        /// <returns>IEnumerable&lt;IFileInfo&gt;.</returns>
        IEnumerable<IFileInfo> Read(string path, IEnumerable<string> allowedPaths = null, bool searchSubFolders = true);

        #endregion Methods
    }
}
