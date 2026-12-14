//------------------------------------------------------------------------------
// <copyright file="VSQuickNavigationPackage.cs" company="Company">
//     Copyright (c) Company.  All rights reserved.
// </copyright>
//------------------------------------------------------------------------------

using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using System;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;

namespace VS_QuickNavigation
{
	/// <summary>
	/// This is the class that implements the package exposed by this assembly.
	/// </summary>
	/// <remarks>
	/// <para>
	/// The minimum requirement for a class to be considered a valid package for Visual Studio
	/// is to implement the IVsPackage interface and register itself with the shell.
	/// This package uses the helper classes defined inside the Managed Package Framework (MPF)
	/// to do it: it derives from the Package class that provides the implementation of the
	/// IVsPackage interface and uses the registration attributes defined in the framework to
	/// register itself and its components with the shell. These attributes tell the pkgdef creation
	/// utility what data to put into .pkgdef file.
	/// </para>
	/// <para>
	/// To get loaded into VS, the package must be referred by &lt;Asset Type="Microsoft.VisualStudio.VsPackage" ...&gt; in .vsixmanifest file.
	/// </para>
	/// </remarks>
	[PackageRegistration(UseManagedResourcesOnly = true, AllowsBackgroundLoading = true)]
	[InstalledProductRegistration("#1110", "#1112", Vs_QuickNavigationVersion.Version, IconResourceID = 1400)] // Info on this package for Help/About
	[Guid(VSQuickNavigationPackage.PackageGuidString)]
	[SuppressMessage("StyleCop.CSharp.DocumentationRules", "SA1650:ElementDocumentationMustBeSpelledCorrectly", Justification = "pkgdef, VS and vsixmanifest are valid VS terms")]
	[ProvideAutoLoad(VSConstants.UICONTEXT.SolutionExists_string, PackageAutoLoadFlags.BackgroundLoad)]
	[ProvideMenuResource("Menus.ctmenu", 1)]
	//[ProvideToolWindow(typeof(QuickFileToolWindow))]
	//[ProvideToolWindow(typeof(QuickMethodToolWindow))]
	[ProvideToolWindow(typeof(QuickReferencesToolWindow))]
	[ProvideOptionPage(typeof(Options.OptionsDialogPage), "QuickNavigation", "Settings", 0, 0, supportsAutomation: true)]
	public sealed class VSQuickNavigationPackage : AsyncPackage
	{
		/// <summary>
		/// VSQuickNavigationPackage GUID string.
		/// </summary>
		public const string PackageGuidString = "62b5614a-f04f-40af-9fe6-67d3e05ff7ad";

		/// <summary>
		/// Initializes a new instance of the <see cref="VSQuickNavigationPackage"/> class.
		/// </summary>
		public VSQuickNavigationPackage()
		{
			Common.Instance.Package = this;
		}

		#region Package Members

		/// <summary>
		/// Initialization of the package; this method is called right after the package is sited, so this is the place
		/// where you can put all the initialization code that rely on services provided by VisualStudio.
		/// </summary>
		protected override async System.Threading.Tasks.Task InitializeAsync(System.Threading.CancellationToken cancellationToken, IProgress<ServiceProgressData> progress)
		{
			await base.InitializeAsync(cancellationToken, progress);

			var dte2 = await Common.Instance.GetServiceAsyncAs<SDTE, EnvDTE80.DTE2>();
			var shell = await Common.Instance.GetServiceAsyncAs<SVsShell, IVsShell>();
			var solution = await Common.Instance.GetServiceAsyncAs<SVsSolution, IVsSolution2>();
			var statusBar = await Common.Instance.GetServiceAsyncAs<SVsStatusbar, IVsStatusbar>();

			Utils.CTagsGenerator.CTagsTask.CreateInstance();

			// Switches to the UI thread in order to consume some services used in command initialization
			await JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);

			Common.Instance.DTE2 = dte2;
			Common.Instance.Shell = shell;
			Common.Instance.Solution = solution;
			Common.Instance.StatusBar = statusBar;
			Common.Instance.Settings = new Settings();

			Common.Instance.Settings.LoadSettingsFromStorage();

			Common.Instance.SolutionWatcher = new SolutionWatcher();

			QuickFileCommand.Initialize(this);
			QuickHistoryCommand.Initialize(this);
			QuickMethodCommand.Initialize(this);
			QuickSymbolCommand.Initialize(this);
			QuickGotoCommand.Initialize(this);
			QuickReferencesCommand.Initialize(this);
			QuickPasteCommand.Initialize(this);
			QuickCleanCommand.Initialize(this);
		}

		protected override void Dispose(bool disposing)
		{
			if (disposing)
			{
				QuickPasteCommand.Dispose(this);

				if (Common.Instance.SolutionWatcher != null)
				{
					Common.Instance.SolutionWatcher.Dispose();
					Common.Instance.SolutionWatcher = null;
				}
				if (Utils.CTagsGenerator.CTagsTask.GetInstance() != null)
				{
					Utils.CTagsGenerator.CTagsTask.GetInstance().Dispose();
				}
			}

			base.Dispose(disposing);
		}

		#endregion Package Members
	}
}
