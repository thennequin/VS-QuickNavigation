using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using System;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;

namespace VS_QuickNavigation
{
	public class Common
	{
		private static readonly Lazy<Common> instance = new Lazy<Common>(() => new Common());

		private Common()
		{
			string assemblyLocation = Assembly.GetExecutingAssembly().Location;
			if (!string.IsNullOrEmpty(assemblyLocation))
			{
				ExtensionFolder = Path.GetDirectoryName(assemblyLocation);
			}
			else
			{
				ExtensionFolder = Path.GetDirectoryName(Uri.UnescapeDataString(
					new Uri(Assembly.GetExecutingAssembly().CodeBase).LocalPath));
			}
		}

		public static Common Instance
		{
			get
			{
				return instance.Value;
			}
		}

		public VSQuickNavigationPackage Package { get; set; }

		public EnvDTE80.DTE2 DTE2 { get; set; }
		public IVsShell Shell { get; set; }
		public IVsSolution Solution { get; set; }

		public async Task<R> GetServiceAsyncAs<T, R>() where R : class
		{
			object service = await AsyncServiceProvider.GlobalProvider.GetServiceAsync(typeof(T));
			if (service == null && Package != null)
			{
				service = await Package.GetServiceAsync(typeof(T));
			}
			return service as R;
		}

		public Task<T> GetServiceAsync<T>() where T : class
		{
			return GetServiceAsyncAs<T, T>();
		}

		public T GetService<T>() where T : class
		{
			return GetServiceAs<T, T>();
		}

		public R GetServiceAs<T, R>() where R : class
		{
			if (ThreadHelper.CheckAccess())
			{
				object service = Microsoft.VisualStudio.Shell.Package.GetGlobalService(typeof(T));
				if (service != null)
				{
					return service as R;
				}
			}

			return ThreadHelper.JoinableTaskFactory.Run(() => GetServiceAsyncAs<T, R>());
		}

		public SolutionWatcher SolutionWatcher { get; set; }
		public Settings Settings { get; set; }

		public string ExtensionFolder { get; private set; }
		public string DataFolder
		{
			get
			{
				string dataFolder = Path.Combine(ExtensionFolder, "Data");
				if (!Directory.Exists(dataFolder))
				{
					Directory.CreateDirectory(dataFolder);
				}
				return dataFolder;
			}
		}

		public void ShowOptionsPage()
		{
			Package?.ShowOptionPage(typeof(Options.OptionsDialogPage));
		}
	}
}
