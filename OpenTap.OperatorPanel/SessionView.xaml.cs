using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using Keysight.Ccl.Wsl.UI;
using Keysight.OpenTap.Gui;
using Keysight.OpenTap.Wpf;
using OpenTap;

namespace Keysight.OperatorPanel.Extended
{
    /// <summary>
    /// The inner panel, one panel represents one session, one play button, etc.
    /// but it shares the currently loaded test plan with other panels.
    /// </summary>
    public partial class SessionView : UserControl
    {
        public ITapDockContext Context { get; }
        public OperatorPanelViewModel ViewModel { get;  } 
        
        readonly TraceSource log = Log.CreateSource("OperatorUI");

        public SessionView(ITapDockContext context, OperatorPanelSetting operatorPanelSetting, OperatorPanelViewModel vm = null)
        {
            ViewModel = vm ?? new OperatorPanelViewModel();
            Context = context;
            ViewModel.operatorPanelSetting = operatorPanelSetting ?? new OperatorPanelSetting();
            ViewModel.Context = context;
            
            InitializeComponent();
            
            IsVisibleChanged += OnIsVisibleChanged;
        }

        void OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if(Equals(e.NewValue, true))
                RenderDispatch.RenderingSlow += RenderDispatch_OnRenderingSlow;
            else 
                RenderDispatch.RenderingSlow -= RenderDispatch_OnRenderingSlow;
        }

        /// <summary> Update the time in the UI every 4th frame or so.</summary>
        void RenderDispatch_OnRenderingSlow(object sender, EventArgs e) => ViewModel.UpdateTime();
        
        void StartButton_Clicked(object sender, RoutedEventArgs e) => ViewModel.ExecuteTestPlan();
        void StopButton_Clicked(object sender, RoutedEventArgs e) => ViewModel.StopTestPlan();
        void DutIdEntered_OnClick(object sender, RoutedEventArgs e)
        {
            ViewModel.DutIdEntered();
            var parent = this.TryFindParent<StackPanel>();
            parent?.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
            parent?.FindVisualChild<TextBox>()?.SelectAll();
        }
        void DutEnter_VisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (Equals(true, e.NewValue))
            {
                (sender as TextBox)?.Focus();
                (sender as TextBox)?.SelectAll();
            }
        }
        
        void DutEnter_HandleReturn(object sender, KeyEventArgs e)
        {
            // continue when return is hit.
            if (e.Key == Key.Return)
            {
                ViewModel.DutIdEntered();
                var parent = sender as StackPanel;
                parent?.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
                GuiHelpers.GuiInvokeAsync(() =>
                {
                    parent?.FindVisualChild<TextBox>()?.SelectAll();
                });
            }
            else
            {
                e.Handled = false;
            }
        }

        /// <summary>
        /// Model for for when the user wants to change the name of the panel.
        /// </summary>
        [Display("Edit the name of this panel.")]
        public class ChangeName
        {
            [Layout(LayoutMode.FullRow)]
            public string NewName { get; set; }

            [Submit]
            [Layout(LayoutMode.FloatBottom|LayoutMode.FullRow)]
            public OkCancel Submit { get; set; } = OkCancel.Cancel;

            public enum OkCancel
            {
                Ok,
                Cancel
            }
        }

        void ChangeName_Clicked(object sender, RoutedEventArgs e)
        {
            // use UserInput.Request to change the name. of the panel.
            var name = new ChangeName { NewName = ViewModel.Name };
            
            UserInput.Request(name);
            if (name.Submit == ChangeName.OkCancel.Ok)
            {
                ViewModel.Name = name.NewName;
                OperatorPanelSettings.Current.Save();
            }
        }

        void EditParameters_Clicked(object sender, RoutedEventArgs e)
        {
            // Clone the test plan by serializing to an XML byte array
            // and then reload the XML.
            
            var xml = Context.Plan.GetCachedXml();
            if (xml == null)
            {
                var str = new MemoryStream();
                Context.Plan.Save(str);
                xml = str.ToArray();
            }
            
            var setting = ViewModel.operatorPanelSetting;
            
            // create a temporary plan.
            var tmpPlan = TestPlan.Load(new MemoryStream(xml), Context.Plan.Path);
            
            // load all the currently defined settings. AnnotationCollection is used to figure out which things
            // can easily be stored as a string.
            var a = AnnotationCollection.Annotate(tmpPlan);
            foreach (var member in a.Get<IMembersAnnotation>().Members)
            {
                var str = member.Get<IStringValueAnnotation>();
                if (str == null) continue; // this parameter cannot be set.
                var name = member.Get<IDisplayAnnotation>()?.Name;
                var param = setting.Parameters.FirstOrDefault(x => x.Name == name);
                if (param == null) continue;
                try
                {
                    str.Value = param.Value;
                }
                catch
                {
                        
                }
            }

            // write the data to the object.
            a.Write();

            // popup a UI allowing to edit the temporary plan settings.
            UserInput.Request(tmpPlan);
            
            // write back the changes to the component settings. Again use annotation collection.
            foreach (var member in AnnotationCollection.Annotate(tmpPlan).Get<IMembersAnnotation>().Members)
            {
                if (member.Get<IMemberAnnotation>()?.Member is IParameterMemberData)
                {
                    var stringValue = member.Get<IStringValueAnnotation>()?.Value;
                    var name = member.Get<IDisplayAnnotation>()?.Name;
                    if (stringValue == null || name == null)
                        continue;
                    var param = setting.Parameters.FirstOrDefault(p => p.Name == name);
                    if (param == null)
                    {
                        param = new PanelParameter
                        {
                            Name = name
                        };
                        setting.Parameters.Add(param);
                    }else if (param.Value == stringValue)
                        continue;

                    param.Value = stringValue;
                    log.Info("Setting {0} = {1}", name, stringValue);
                }
            }
            
            // save the changes to disk.
            OperatorPanelSettings.Current.Save();
        }

        // Path to the editable barcode map file, located next to the DLL in the package folder.
        static string BarcodePlanMapPath =>
            Path.Combine(Path.GetDirectoryName(typeof(SessionView).Assembly.Location), "barcode-map.txt");

        // Reads barcode-map.txt fresh on every call so edits take effect without restarting the Editor.
        // Creates the file with a default template on first run so users know where to add entries.
        // Format: one BARCODE=C:\path\to\plan.TapPlan per line; lines starting with # are ignored.
        Dictionary<string, string> LoadBarcodePlanMap()
        {
            var path = BarcodePlanMapPath;
            if (!File.Exists(path))
            {
                File.WriteAllText(path,
                    "# Barcode to Test Plan mapping for Operator Panel Extended\r\n" +
                    "# Format:  BARCODE=C:\\full\\path\\to\\plan.TapPlan\r\n" +
                    "# - One entry per line\r\n" +
                    "# - Barcode matching is case-insensitive\r\n" +
                    "# - Lines starting with # are comments and are ignored\r\n" +
                    "# - Edits take effect immediately; no rebuild or restart required\r\n" +
                    "#\r\n" +
                    "# Examples:\r\n" +
                    "# SN-BATTERY-A=C:\\TestPlans\\BatteryCharge.TapPlan\r\n" +
                    "# SN-BATTERY-B=C:\\TestPlans\\BatteryDischarge.TapPlan\r\n");
                log.Info("Created default barcode map file: {0}", path);
            }
            return File.ReadAllLines(path)
                .Where(l => !string.IsNullOrWhiteSpace(l) && !l.TrimStart().StartsWith("#") && l.Contains("="))
                .Select(l => l.Split(new[] { '=' }, 2))
                .Where(p => p.Length == 2)
                .ToDictionary(p => p[0].Trim(), p => p[1].Trim(), StringComparer.OrdinalIgnoreCase);
        }

        void OpenTestPlan_Clicked(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFileDialog
            {
                Title = "Open Test Plan",
                Filter = "Test Plan Files (*.TapPlan)|*.TapPlan|All Files (*.*)|*.*",
                CheckFileExists = true
            };
            if (dialog.ShowDialog() == true)
                ViewModel.LoadTestPlan(dialog.FileName);
        }

        void BarcodeBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Return) return;
            e.Handled = true;
            var box = (TextBox)sender;
            var barcode = box.Text.Trim();
            box.Clear();
            var map = LoadBarcodePlanMap();
            if (map.TryGetValue(barcode, out var planPath))
                ViewModel.LoadTestPlan(planPath);
            else
                log.Warning("No test plan mapped to barcode '{0}'. Edit: {1}", barcode, BarcodePlanMapPath);
        }

        void ViewLog_OnClick(object sender, RoutedEventArgs e)
        {
            // open a log panel an show the current messages.
            var panel = new LogPanel();
            panel.AddLogMessages(ViewModel.LogEvents);
            var dialog = new WslDialog
            {
                Content = panel,
                Title = $"{ViewModel.Name}: log",
                Owner = Window.GetWindow(this),
                Width = 700,
                Height= 450,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                SizeToContent = SizeToContent.Manual
            };
            dialog.Show();
        }
    }
}