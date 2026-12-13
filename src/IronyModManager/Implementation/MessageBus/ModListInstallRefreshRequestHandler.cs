// ***********************************************************************
// Assembly         : IronyModManager
// Author           : Mario
// Created          : 02-22-2021
//
// Last Modified By : Mario
// Last Modified On : 02-22-2021
// ***********************************************************************
// <copyright file="ModListInstallRefreshRequestHandler.cs" company="Mario">
//     Mario
// </copyright>
// <summary></summary>
// ***********************************************************************
using System;
using System.Reactive.Disposables;
using System.Threading;
using System.Threading.Tasks;
using IronyModManager.Implementation.MessageBus.Events;
using IronyModManager.Shared.MessageBus;

namespace IronyModManager.Implementation.MessageBus
{
    /// <summary>
    /// Class ModListInstallRefreshRequestHandler.
    /// Implements the <see cref="IronyModManager.Shared.MessageBus.BaseMessageBusConsumer{IronyModManager.Implementation.MessageBus.Events.ModListInstallRefreshRequestEvent}" />
    /// </summary>
    /// <seealso cref="IronyModManager.Shared.MessageBus.BaseMessageBusConsumer{IronyModManager.Implementation.MessageBus.Events.ModListInstallRefreshRequestEvent}" />
    public class ModListInstallRefreshRequestHandler : BaseMessageBusConsumer<ModListInstallRefreshRequestEvent>
    {
        private Func<ModListInstallRefreshRequestEvent, Task<bool>> nativeImportReceiver;

        public IDisposable RegisterNativeImportReceiver(Func<ModListInstallRefreshRequestEvent, Task<bool>> receiver)
        {
            ArgumentNullException.ThrowIfNull(receiver);
            if (Interlocked.CompareExchange(ref nativeImportReceiver, receiver, null) != null)
            {
                throw new InvalidOperationException("A native import refresh receiver is already registered.");
            }
            return Disposable.Create(() => Interlocked.CompareExchange(ref nativeImportReceiver, null, receiver));
        }

        public override async Task OnHandle(ModListInstallRefreshRequestEvent request)
        {
            if (request.ExpectedGame == null)
            {
                await base.OnHandle(request);
                return;
            }

            var receiver = Volatile.Read(ref nativeImportReceiver);
            if (receiver == null)
            {
                return;
            }
            try
            {
                request.ImportRefreshSucceeded = await receiver(request);
            }
            catch (Exception exception)
            {
                request.ImportRefreshFailure = exception;
            }
        }
    }
}
