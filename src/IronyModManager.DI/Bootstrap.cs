// ***********************************************************************
// Assembly         : IronyModManager.DI
// Author           : Mario
// Created          : 01-10-2020
//
// Last Modified By : Mario
// Last Modified On : 06-10-2020
// ***********************************************************************
// <copyright file="Bootstrap.cs" company="IronyModManager.DI">
//     Copyright (c) Mario. All rights reserved.
// </copyright>
// <summary></summary>
// ***********************************************************************
using IronyModManager.DI.Assemblies;
using IronyModManager.DI.Extensions;
using IronyModManager.DI.Mappers;
using IronyModManager.DI.MessageBus;
using IronyModManager.DI.PostStartup;
using SimpleInjector;

namespace IronyModManager.DI
{
    /// <summary>
    /// Class Bootstrap.
    /// </summary>
    public static class Bootstrap
    {
        #region Methods

        /// <summary>
        /// Posts the startup.
        /// </summary>
        public static void PostStartup()
        {
            PostStartupFinder.FindAndExecute(AssemblyFinder.Find());
        }

        /// <summary>
        /// Configures the container and registers official modules.
        /// </summary>
        /// <param name="opts">The opts.</param>
        public static void Setup(DIOptions opts)
        {
            DIContainer.Init(opts);

            ConfigureOptions(opts.Container);
            ConfigureExtensions(opts.Container);

            RegisterAssemblies();
        }

        /// <summary>
        /// Configures the extensions.
        /// </summary>
        /// <param name="container">The container.</param>
        private static void ConfigureExtensions(Container container)
        {
            container.AllowResolvingFuncFactories();
            container.AllowResolvingLazyFactories();
            container.AllowResolvingParameterizedFuncFactories();
        }

        /// <summary>
        /// Configures the options.
        /// </summary>
        /// <param name="container">The container.</param>
        private static void ConfigureOptions(Container container)
        {
            container.Options.AllowOverridingRegistrations = true;
            // Restore default 4.x settings
            container.Options.EnableAutoVerification = false;
            container.Options.ResolveUnregisteredConcreteTypes = true;
        }

        /// <summary>
        /// Registers the validated modules, mapper profiles and message handlers.
        /// </summary>
        private static void RegisterAssemblies()
        {
            AssemblyManager.RegisterHandlers();
            var assemblies = AssemblyFinder.Find();

            var container = DIContainer.Container;
            container.RegisterPackages(assemblies);

            var config = MapperFinder.Find(assemblies);
            container.RegisterInstance(config);
            container.Register(() => config.CreateMapper(container.GetInstance));

            MessageBusRegistration.Register(assemblies);
        }

        #endregion Methods
    }
}
