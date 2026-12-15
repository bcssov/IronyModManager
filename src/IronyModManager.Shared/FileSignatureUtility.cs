// ***********************************************************************
// Assembly         : IronyModManager.Shared
// Author           : Mario
// Created          : 07-20-2022
//
// Last Modified By : Mario
// Last Modified On : 06-19-2026
// ***********************************************************************
// <copyright file="FileSignatureUtility.cs" company="Mario">
//     Mario
// </copyright>
// <summary></summary>
// ***********************************************************************

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace IronyModManager.Shared
{
    /// <summary>
    /// Class FileSignatureUtility.
    /// </summary>
    public static class FileSignatureUtility
    {
        #region Fields

        /// <summary>
        /// The image identifier
        /// </summary>
        private static readonly string[] imageIds = ["image"];

        /// <summary>
        /// The text identifier
        /// </summary>
        private static readonly string[] textIds = ["text", "application/json"];

        /// <summary>
        /// The whitelisted text extensions
        /// </summary>
        private static readonly string[] whitelistedTextExtensions = [".mod"];

        #endregion Fields

        #region Methods

        /// <summary>
        /// Determines whether [is image file] [the specified filename].
        /// </summary>
        /// <param name="filename">The filename.</param>
        /// <returns><c>true</c> if [is image file] [the specified filename]; otherwise, <c>false</c>.</returns>
        public static bool IsImageFile(string filename)
        {
            return IsOfType(filename, imageIds, Constants.ImageExtensions);
        }

        /// <summary>
        /// Determines whether [is text file] [the specified filename].
        /// </summary>
        /// <param name="filename">The filename.</param>
        /// <param name="stream">The stream.</param>
        /// <returns><c>true</c> if [is text file] [the specified filename]; otherwise, <c>false</c>.</returns>
        public static bool IsTextFile(string filename, Stream stream)
        {
            return IsOfType(filename, stream, textIds, Constants.TextExtensions);
        }

        /// <summary>
        /// Determines whether [is text file] [the specified filename].
        /// </summary>
        /// <param name="filename">The filename.</param>
        /// <returns><c>true</c> if [is text file] [the specified filename]; otherwise, <c>false</c>.</returns>
        public static bool IsTextFile(string filename)
        {
            return IsOfType(filename, textIds, Constants.TextExtensions);
        }

        /// <summary>
        /// Determines whether [is of type] [the specified filename].
        /// </summary>
        /// <param name="filename">The filename.</param>
        /// <param name="stream">The stream.</param>
        /// <param name="ids">The ids.</param>
        /// <param name="extensions">The extensions.</param>
        /// <returns><c>true</c> if [is of type] [the specified filename]; otherwise, <c>false</c>.</returns>
        private static bool IsOfType(string filename, Stream stream, string[] ids, string[] extensions)
        {
            if (stream == null)
            {
                return false;
            }

            using var ms = new MemoryStream();
            stream.Seek(0, SeekOrigin.Begin);
            stream.CopyTo(ms);
            stream.Seek(0, SeekOrigin.Begin);
            ms.Seek(0, SeekOrigin.Begin);
            return Detect(filename, ms, ids, extensions);
        }

        // Reports own the seekable stream. Inspect the same bytes without cloning the payload.
        public static bool IsReportText(string filename, Stream stream) =>
            Detect(filename, stream, textIds, Constants.TextExtensions);

        private static bool Detect(string filename, Stream ms, string[] ids, string[] extensions)
        {
            if (whitelistedTextExtensions.Any(e => filename.EndsWith(e, StringComparison.OrdinalIgnoreCase) && extensions.Any(a => a.Equals(e, StringComparison.OrdinalIgnoreCase))))
            {
                return true;
            }
            else if (PommaLabs.MimeTypes.MimeTypeMap.TryGetMimeType(ms, Path.GetFileName(filename), out var mimeType))
            {
                var result = ids.Any(p => mimeType.StartsWith(p, StringComparison.OrdinalIgnoreCase) && IsValidTextFile(ms));
                return result;
            }
            else
            {
                mimeType = MimeTypes.GetMimeType(filename);
                if (mimeType != MimeTypes.FallbackMimeType)
                {
                    return ids.Any(p => mimeType.StartsWith(p, StringComparison.OrdinalIgnoreCase));
                }
            }

            return extensions.Any(s => filename.EndsWith(s, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// Determines whether [is of type] [the specified filename].
        /// </summary>
        /// <param name="filename">The filename.</param>
        /// <param name="ids">The ids.</param>
        /// <param name="extensions">The extensions.</param>
        /// <returns><c>true</c> if [is of type] [the specified filename]; otherwise, <c>false</c>.</returns>
        private static bool IsOfType(string filename, string[] ids, string[] extensions)
        {
            if (whitelistedTextExtensions.Any(e => filename.EndsWith(e, StringComparison.OrdinalIgnoreCase) && extensions.Any(a => a.Equals(e, StringComparison.OrdinalIgnoreCase))))
            {
                return true;
            }
            else if (PommaLabs.MimeTypes.MimeTypeMap.TryGetMimeType(Path.GetFileName(filename), out var mimeType))
            {
                return ids.Any(p => mimeType.StartsWith(p, StringComparison.OrdinalIgnoreCase));
            }
            else
            {
                mimeType = MimeTypes.GetMimeType(filename);
                if (mimeType != MimeTypes.FallbackMimeType)
                {
                    return ids.Any(p => mimeType.StartsWith(p, StringComparison.OrdinalIgnoreCase));
                }
            }

            return extensions.Any(s => filename.EndsWith(s, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// Determines whether [is valid text file] [the specified stream].
        /// </summary>
        /// <param name="stream">The stream.</param>
        /// <returns><c>true</c> if [is valid text file] [the specified stream]; otherwise, <c>false</c>.</returns>
        private static bool IsValidTextFile(Stream stream)
        {
            // Same as the library does only backwards just to be sure
            try
            {
                if (stream.Length < 512)
                {
                    return true;
                }

                stream.Seek(-512, SeekOrigin.End);
                var buffer = new byte[512];
                var byteCount = stream.Read(buffer, 0, buffer.Length);

                var suspicious = 0;

                for (var i = 0; i < byteCount; i++)
                {
                    var b = buffer[i];

                    switch (b)
                    {
                        case 0x00:
                            return false;
                        case < 0x09:
                        case > 0x0D and < 0x20:
                            suspicious++;
                            break;
                    }
                }

                return suspicious <= byteCount / 20;
            }
            catch
            {
                return false;
            }
        }

        #endregion Methods
    }
}
