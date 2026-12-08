using System;
using System.Collections.Generic;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace VS_QuickNavigation.Data
{
	public static class FileIcon
	{
		static readonly object sLock = new object();
		static readonly Dictionary<string, BitmapSource> sExtensionsIcons = new Dictionary<string, BitmapSource>(StringComparer.OrdinalIgnoreCase);

		static public BitmapSource GetIcon(string file)
		{
			if (string.IsNullOrEmpty(file))
			{
				return null;
			}

			string ext;
			try
			{
				ext = Path.GetExtension(file) ?? string.Empty;
			}
			catch (ArgumentException)
			{
				return null;
			}

			lock (sLock)
			{
				BitmapSource oBmpSource;
				if (sExtensionsIcons.TryGetValue(ext, out oBmpSource))
				{
					return oBmpSource;
				}
			}

			BitmapSource bmpSrc = null;
			try
			{
				if (File.Exists(file))
				{
					using (var sysicon = System.Drawing.Icon.ExtractAssociatedIcon(file))
					{
						if (sysicon != null)
						{
							bmpSrc = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(
								sysicon.Handle,
								System.Windows.Int32Rect.Empty,
								BitmapSizeOptions.FromEmptyOptions());
						}
					}
				}
			}
			catch (Exception) { }

			if (bmpSrc != null && bmpSrc.Width > 16)
			{
				bmpSrc = new TransformedBitmap(bmpSrc,
					new ScaleTransform(
						16.0 / bmpSrc.PixelWidth,
						16.0 / bmpSrc.PixelHeight));
			}

			if (bmpSrc != null && bmpSrc.CanFreeze)
			{
				bmpSrc.Freeze();
			}

			if (bmpSrc != null)
			{
				lock (sLock)
				{
					sExtensionsIcons[ext] = bmpSrc;
				}
			}

			return bmpSrc;
		}
	}
}
