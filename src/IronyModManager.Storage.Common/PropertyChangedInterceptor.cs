// ***********************************************************************
// Assembly         : IronyModManager.Storage.Common
// Author           : Mario
// Created          : 01-20-2020
//
// Last Modified By : Mario
// Last Modified On : 01-29-2020
// ***********************************************************************
// <copyright file="PropertyChangedInterceptor.cs" company="Mario">
//     Mario
// </copyright>
// <summary></summary>
// ***********************************************************************
using System.Collections.Generic;
using System;
using System.Reflection;
using Castle.DynamicProxy;
using IronyModManager.Shared;

namespace IronyModManager.Storage.Common
{
    /// <summary>
    /// Class PropertyChangedInterceptor.
    /// Implements the <see cref="IronyModManager.Shared.PropertyChangedInterceptorBase" />
    /// Implements the <see cref="Castle.DynamicProxy.IInterceptor" />
    /// </summary>
    /// <typeparam name="T"></typeparam>
    /// <seealso cref="IronyModManager.Shared.PropertyChangedInterceptorBase" />
    /// <seealso cref="Castle.DynamicProxy.IInterceptor" />
    [ExcludeFromCoverage("Logic is tested in models.")]
    public class PropertyChangedInterceptor<T> : PropertyChangedInterceptorBase, IInterceptor where T : IDatabase
    {
        #region Methods

        /// <summary>
        /// Fires the event.
        /// </summary>
        /// <param name="invocation">The invocation.</param>
        /// <param name="prop">The property.</param>
        protected override void FireEvent(IInvocation invocation, PropertyInfo prop)
        {
            var database = (IDatabase)invocation.Proxy;
            var previous = prop.GetValue(invocation.InvocationTarget);
            database.OnPropertyChanging(prop.Name);
            invocation.Proceed();
            try
            {
                // Storage replaces detached values under its lock. Jot writes the whole
                // database synchronously during this notification.
                database.OnPropertyChanged(prop.Name);
            }
            catch
            {
                // Restore the original reference on the target, bypassing the proxy.
                // A second notification would attempt another write during recovery.
                prop.SetValue(invocation.InvocationTarget, previous);
                throw;
            }
        }

        #endregion Methods
    }
}
