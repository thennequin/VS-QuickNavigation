using Microsoft.VisualStudio.Shell;
using System;
using System.Collections.Generic;
using System.ComponentModel.Design;
using System.Linq;
using System.Windows.Controls;
using VS_QuickNavigation.Utils;
using VS_QuickNavigation.Data;

namespace VS_QuickNavigation
{
	internal sealed class QuickGotoCommand
	{
		public const int CommandId = 0x0104;
		public static readonly Guid CommandSet = new Guid("ad64a987-3060-494b-94c1-07bab75f9da3");

		private readonly Package package;

		ContextMenu m_oContextMenu;

		private QuickGotoCommand(Package package)
		{
			if (package == null)
			{
				throw new ArgumentNullException("package");
			}

			this.package = package;

			OleMenuCommandService commandService = Common.Instance.GetService<IMenuCommandService>() as OleMenuCommandService;
			if (commandService != null)
			{
				var menuCommandID = new CommandID(CommandSet, CommandId);
				var menuItem = new MenuCommand(this.GotoCurrentWord, menuCommandID);
				commandService.AddCommand(menuItem);
			}

			m_oContextMenu = new ContextMenu();
		}

		public static QuickGotoCommand Instance
		{
			get;
			private set;
		}

		public static void Initialize(Package package)
		{
			Instance = new QuickGotoCommand(package);
		}

		static int s_iMaxSymbolTypeNameLen = 0;
		static void FillSymbolMenuItem(Data.SymbolData oSymbol, MenuItem oMenuItem)
		{
			TextBlock oTextBlock = new TextBlock();

			// Cache max len of types description
			if (s_iMaxSymbolTypeNameLen == 0)
			{
				foreach (ESymbolType eType in Enum.GetValues(typeof(ESymbolType)))
				{
					s_iMaxSymbolTypeNameLen = Math.Max(s_iMaxSymbolTypeNameLen, eType.GetDescription().Length);
				}
			}

			System.Windows.Documents.Run oSymbolTypeText = new System.Windows.Documents.Run($"{oSymbol.Type.GetDescription()} : ".PadRight(s_iMaxSymbolTypeNameLen + 3) + "\t");
			oTextBlock.Inlines.Add(oSymbolTypeText);

			System.Windows.Documents.Run oScopeText = new System.Windows.Documents.Run(oSymbol.ScopePretty);
			oScopeText.FontWeight = System.Windows.FontWeight.FromOpenTypeWeight(600);
			oTextBlock.Inlines.Add(oScopeText);

			System.Windows.Documents.Run oSymbolText = new System.Windows.Documents.Run(oSymbol.Symbol);
			oSymbolText.FontWeight = System.Windows.FontWeight.FromOpenTypeWeight(700);
			oTextBlock.Inlines.Add(oSymbolText);

			System.Windows.Documents.Run oParametersText = new System.Windows.Documents.Run(oSymbol.Parameters);
			oParametersText.FontWeight = System.Windows.FontWeight.FromOpenTypeWeight(500);
			oTextBlock.Inlines.Add(oParametersText);

			oMenuItem.Tag = oSymbol;
			oMenuItem.Icon = oSymbol.Type.GetImage();
			oMenuItem.Header = oTextBlock;
			oMenuItem.InputGestureText = $"\t{oSymbol.AssociatedFilename}:{oSymbol.StartLine}";
		}

		private void GotoCurrentWord(object sender, EventArgs e)
		{
			EnvDTE.Document activeDoc = Common.Instance.DTE2?.ActiveDocument;
			if (activeDoc == null)
				return;

			string sCurrentWord = CommonUtils.GetCurrentWord();

			if (string.IsNullOrWhiteSpace(sCurrentWord))
				return;

			int iCurrentLine = CommonUtils.GetCurrentLine();
			string sCurrentFile = (activeDoc.FullName ?? string.Empty).ToLowerInvariant();

			Data.SymbolData originSymbol = null;
			List<Data.SymbolData> symbols = null;
			//Search in local file
			List<Data.SymbolData> documentSymbols = CTagsGenerator.GeneratorFromDocument(activeDoc)?.ToList();

			List<Data.SymbolData> solutionSymbols = Common.Instance.SolutionWatcher.Files
				.Where(file => file != null && file.Symbols != null)
				.SelectMany(file => file.Symbols)
				.ToList();

			if (documentSymbols != null)
			{
				originSymbol = documentSymbols.FirstOrDefault(s => s.StartLine == iCurrentLine && CommonUtils.IsLastWord(s.Symbol, sCurrentWord));
			}

			if (originSymbol != null)
			{
				if (originSymbol.Type == Data.ESymbolType.Method)
				{
					//Search prototype
					symbols = solutionSymbols.Where(s => s.Type == Data.ESymbolType.MethodPrototype && s.ScopePretty == originSymbol.ScopePretty && s.Symbol == originSymbol.Symbol).ToList();
				}
				else if (originSymbol.Type == Data.ESymbolType.MethodPrototype)
				{
					//Search method
					symbols = solutionSymbols.Where(s => s.Type == Data.ESymbolType.Method && s.ScopePretty == originSymbol.ScopePretty && s.Symbol == originSymbol.Symbol).ToList();
				}
			}

			// Search in symbols of current document
			if ((symbols == null || symbols.Count == 0) && documentSymbols != null)
			{
				symbols = documentSymbols
					.Where(s => s.StartLine < iCurrentLine && CommonUtils.IsLastWord(s.Symbol, sCurrentWord))
					.OrderBy(s => s.Type)
					.ToList();
			}

			// Search in solution
			if (symbols == null || symbols.Count == 0)
			{
				symbols = solutionSymbols
					.Where(s => CommonUtils.ContainsWord(s.Symbol, sCurrentWord) &&
						(s.StartLine != iCurrentLine || s.AssociatedFile == null || !string.Equals(s.AssociatedFile.Path, sCurrentFile, StringComparison.OrdinalIgnoreCase)))
					.OrderBy(s => s.Type)
					.ToList();
			}

			if (symbols != null && symbols.Count > 0)
			{
				Data.SymbolData oClassSymbol = (originSymbol != null && originSymbol.Type.IsContainer()) ? originSymbol : symbols.FirstOrDefault(s => s.Type == Data.ESymbolType.Class);
				List<Data.SymbolData> lBaseClasses = new List<Data.SymbolData>();
				List<Data.SymbolData> lInheritedClasses = new List<Data.SymbolData>();

				if (oClassSymbol != null)
				{
					//Base
					if (oClassSymbol.Inherits != null && oClassSymbol.Inherits.Length > 0)
					{
						foreach (string sBase in oClassSymbol.Inherits)
						{
							Data.SymbolData oBaseSymbol = solutionSymbols.FirstOrDefault(s => s.Type.IsContainer() && s.Symbol == sBase);
							if (oBaseSymbol != null)
							{
								lBaseClasses.Add(oBaseSymbol);
							}
						}
					}

					//Inherited
					IEnumerable<Data.SymbolData> inheritsClass = solutionSymbols.Where(s => s.Type.IsContainer() && s.Inherits != null && s.Inherits.Any(i => CommonUtils.IsLastWord(i, oClassSymbol.Symbol)));
					lInheritedClasses.AddRange(inheritsClass);
				}

				if (symbols.Count == 1 && lBaseClasses.Count == 0 && lInheritedClasses.Count == 0)
				{
					CommonUtils.GotoSymbol(symbols[0]);
				}
				else
				{
					System.Windows.Point oPoint;
					if (CommonUtils.GetActiveDocumentCursorScreenPos(out oPoint, true))
					{
						m_oContextMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Absolute;
						m_oContextMenu.PlacementRectangle = new System.Windows.Rect(oPoint, oPoint);

						m_oContextMenu.Items.Clear();

						int iCurrent = 0;
						foreach (Data.SymbolData symbol in symbols)
						{
							MenuItem oItem = new MenuItem();

							FillSymbolMenuItem(symbol, oItem);

							oItem.Click += GotoMenuItem_Click;
							m_oContextMenu.Items.Add(oItem);
							++iCurrent;
							if (iCurrent >= 25)
							{
								m_oContextMenu.Items.Add("...");
								break;
							}
						}

						if (lBaseClasses.Count > 0 || lInheritedClasses.Count > 0)
							m_oContextMenu.Items.Add(new Separator());

						if (lBaseClasses.Count != 0)
						{
							MenuItem oBaseItem = new MenuItem();
							oBaseItem.Header = "Base";

							foreach (Data.SymbolData oBaseClass in lBaseClasses)
							{
								MenuItem oSubBaseItem = new MenuItem();
								FillSymbolMenuItem(oBaseClass, oSubBaseItem);
								oSubBaseItem.Click += GotoMenuItem_Click;
								oBaseItem.Items.Add(oSubBaseItem);
							}
							m_oContextMenu.Items.Add(oBaseItem);
						}

						if (lInheritedClasses.Count != 0)
						{
							MenuItem oInheritedItem = new MenuItem();
							oInheritedItem.Header = "Inherited";

							foreach (Data.SymbolData oInheritedClass in lInheritedClasses)
							{
								MenuItem oSubInheritedItem = new MenuItem();
								FillSymbolMenuItem(oInheritedClass, oSubInheritedItem);
								oSubInheritedItem.Click += GotoMenuItem_Click;
								oInheritedItem.Items.Add(oSubInheritedItem);
							}
							m_oContextMenu.Items.Add(oInheritedItem);
						}

						m_oContextMenu.IsOpen = true;
					}
				}
			}
		}

		static void GotoMenuItem_Click(object sender, System.Windows.RoutedEventArgs e)
		{
			if (sender is MenuItem)
			{
				MenuItem oItem = sender as MenuItem;
				if (oItem.Tag is Data.SymbolData)
				{
					CommonUtils.GotoSymbol(oItem.Tag as Data.SymbolData);
				}
			}
		}
	}
}