// =============================================================================
//  RoomReviewDialog.cs — نافذة مراجعة وتعديل الغرف والأبواب المستخرجة
//  DataGrid تفاعلي مع إمكانية تعديل الاسم والنوع وحذف/إضافة غرف
// =============================================================================
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.EditorInput;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace HvacDuctPlugin
{
    /// <summary>
    /// نافذة مراجعة الغرف — DataGrid تفاعلي
    /// </summary>
    public class RoomReviewDialog : Window
    {
        private readonly RoomExtractionResult _extractionResult;
        private readonly ObservableCollection<RoomReviewItem> _rooms;
        private readonly DataGrid _dgRooms;
        private readonly TextBlock _lblStats;
        private readonly ListBox _lstDoors;
        private readonly DispatcherTimer _highlightTimer;

        public RoomExtractionResult FinalResult => _extractionResult;

        public RoomReviewDialog(RoomExtractionResult extractionResult)
        {
            _extractionResult = extractionResult ?? throw new ArgumentNullException(nameof(extractionResult));

            Title = $"مراجعة الغرف المستخرجة — {extractionResult.ValidRoomCount} غرفة صالحة";
            Width = 950;
            Height = 620;
            MinWidth = 750;
            MinHeight = 500;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ResizeMode = ResizeMode.CanResize;
            Background = new SolidColorBrush(Color.FromRgb(24, 28, 38));
            Foreground = Brushes.White;

            // تحويل الغرف إلى ObservableCollection
            _rooms = new ObservableCollection<RoomReviewItem>(
                _extractionResult.Rooms.Select(r => new RoomReviewItem
                {
                    RoomId = r.RoomId,
                    RoomName = r.RoomName,
                    RoomType = r.RoomType,
                    AreaSqm = Math.Round(r.AreaSqm, 2),
                    Width = Math.Round(r.Width, 0),
                    Height = Math.Round(r.Height, 0),
                    NumberOfDoors = r.NumberOfDoors,
                    DoorTotalWidth = Math.Round(r.DoorTotalWidth, 0),
                    HasColumns = r.HasColumns,
                    IsValid = r.IsValid,
                    ValidationMessage = r.ValidationMessage ?? "",
                    BoundingRadius = Math.Round(r.BoundingCircleRadius, 0),
                    OriginalRoom = r
                }));

            BuildUI();

            // Highlight timer — يحدث إحداثيات الغرفة المحددة في AutoCAD
            _highlightTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            _highlightTimer.Tick += (s, e) => HighlightSelectedRoomInDwg();
        }

        private void BuildUI()
        {
            var root = new Grid { Margin = new Thickness(0) };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Header
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // Grid
            root.RowDefinitions.Add(new RowDefinition { Height = new RowDefinition().Height.Value > 200 ? new GridLength(150) : GridLength.Auto }); // Doors
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Buttons

            // ===== Header =====
            var header = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(18, 22, 30)),
                Padding = new Thickness(16, 10, 16, 10),
                Child = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Children =
                    {
                        new TextBlock
                        {
                            Text = $"📋 مراجعة الغرف — {_extractionResult.ValidRoomCount} صالحة | {_extractionResult.InvalidRoomCount} تحتاج مراجعة",
                            FontSize = 14, FontWeight = FontWeights.Bold,
                            Foreground = new SolidColorBrush(Color.FromRgb(115, 220, 255))
                        },
                        new TextBlock
                        {
                            Text = $"   المساحة الإجمالية: {_extractionResult.TotalAreaSqm:0.0} m²",
                            FontSize = 12,
                            Foreground = new SolidColorBrush(Color.FromRgb(170, 185, 200)),
                            VerticalAlignment = VerticalAlignment.Center,
                            Margin = new Thickness(12, 0, 0, 0)
                        }
                    }
                }
            };
            Grid.SetRow(header, 0);

            // ===== Rooms DataGrid =====
            _dgRooms = new DataGrid
            {
                AutoGenerateColumns = false,
                IsReadOnly = false,
                CanUserAddRows = false,
                CanUserDeleteRows = false,
                SelectionMode = DataGridSelectionMode.Single,
                SelectionUnit = DataGridSelectionUnit.FullRow,
                AlternatingRowBackground = new SolidColorBrush(Color.FromRgb(32, 38, 48)),
                RowBackground = new SolidColorBrush(Color.FromRgb(28, 33, 42)),
                Background = new SolidColorBrush(Color.FromRgb(24, 28, 38)),
                Foreground = Brushes.White,
                RowHeaderWidth = 0,
                HorizontalGridLinesBrush = new SolidColorBrush(Color.FromRgb(50, 58, 72)),
                VerticalGridLinesBrush = new SolidColorBrush(Color.FromRgb(50, 58, 72)),
                BorderThickness = new Thickness(0),
                Margin = new Thickness(12, 8, 12, 4),
                ItemsSource = _rooms
            };

            // أعمدة DataGrid
            _dgRooms.Columns.Add(new DataGridTextColumn
            {
                Header = "الرقم", Binding = new Binding("RoomId"), Width = 60, IsReadOnly = true,
                HeaderStyle = CreateColumnHeaderStyle()
            });
            _dgRooms.Columns.Add(new DataGridTextColumn
            {
                Header = "اسم الغرفة", Binding = new Binding("RoomName"), Width = 120,
                HeaderStyle = CreateColumnHeaderStyle()
            });
            _dgRooms.Columns.Add(new DataGridComboBoxColumn
            {
                Header = "النوع", Width = 130,
                SelectedValueBinding = new Binding("RoomType") { Mode = BindingMode.TwoWay },
                ItemsSource = new[] { "Office", "Meeting", "Corridor", "WC", "Server", "MEP", "Stairwell", "Elevator", "Lobby", "Storage", "Parking", "Other" },
                HeaderStyle = CreateColumnHeaderStyle()
            });
            _dgRooms.Columns.Add(new DataGridTextColumn
            {
                Header = "المساحة (m²)", Binding = new Binding("AreaSqm"), Width = 80, IsReadOnly = true,
                HeaderStyle = CreateColumnHeaderStyle()
            });
            _dgRooms.Columns.Add(new DataGridTextColumn
            {
                Header = "الأبعاد (W×H)", Binding = new Binding("WidthDisplay"), Width = 90, IsReadOnly = true,
                HeaderStyle = CreateColumnHeaderStyle()
            });
            _dgRooms.Columns.Add(new DataGridTextColumn
            {
                Header = "أبواب", Binding = new Binding("NumberOfDoors"), Width = 55, IsReadOnly = true,
                HeaderStyle = CreateColumnHeaderStyle()
            });
            _dgRooms.Columns.Add(new DataGridTextColumn
            {
                Header = "أعمدة", Binding = new Binding("HasColumnsDisplay"), Width = 55, IsReadOnly = true,
                HeaderStyle = CreateColumnHeaderStyle()
            });
            _dgRooms.Columns.Add(new DataGridTextColumn
            {
                Header = "الحالة", Binding = new Binding("IsValidDisplay"), Width = 80, IsReadOnly = true,
                HeaderStyle = CreateColumnHeaderStyle()
            });

            // Selection changed — إظهار تفاصيل الغرفة المحددة
            _dgRooms.SelectionChanged += (s, e) =>
            {
                if (_dgRooms.SelectedItem is RoomReviewItem item)
                    ShowRoomDetails(item.OriginalRoom);
            };

            _dgRooms.MouseDoubleClick += (s, e) =>
            {
                if (_dgRooms.SelectedItem is RoomReviewItem item)
                    HighlightRoomInDrawing(item.OriginalRoom);
            };

            var gridHost = new Border
            {
                Child = _dgRooms,
                Margin = new Thickness(0),
                SnapsToDevicePixels = true
            };
            Grid.SetRow(gridHost, 1);

            // ===== Doors ListBox =====
            var doorsPanel = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(18, 22, 30)),
                Margin = new Thickness(12, 4, 12, 4),
                Padding = new Thickness(8),
                Child = new StackPanel
                {
                    Children =
                    {
                        new TextBlock
                        {
                            Text = "🚪 الأبواب في الغرفة المحددة:",
                            FontSize = 11,
                            Foreground = new SolidColorBrush(Color.FromRgb(160, 175, 195)),
                            Margin = new Thickness(0, 0, 0, 4)
                        },
                        (_lstDoors = new ListBox
                        {
                            Height = 80,
                            Background = new SolidColorBrush(Color.FromRgb(28, 33, 42)),
                            Foreground = Brushes.White,
                            BorderThickness = new Thickness(0),
                            FontSize = 11
                        })
                    }
                }
            };
            Grid.SetRow(doorsPanel, 2);

            // ===== Buttons =====
            var btnRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(12, 8, 12, 12)
            };

            btnRow.Children.Add(CreateButton("✅ تأكيد والاستمرار", Color.FromRgb(35, 150, 95), () => { DialogResult = true; Close(); }));
            btnRow.Children.Add(CreateButton("✏️ تعديل", Color.FromRgb(30, 117, 184), () => EditSelectedRoom()));
            btnRow.Children.Add(CreateButton("🗑 حذف", Color.FromRgb(180, 60, 60), () => DeleteSelectedRoom()));
            btnRow.Children.Add(CreateButton("🔄 تحديث الإحصائيات", Color.FromRgb(60, 68, 80), () => UpdateStats()));

            var btnHost = new Border { Child = btnRow };
            Grid.SetRow(btnHost, 3);

            root.Children.Add(header);
            root.Children.Add(gridHost);
            root.Children.Add(doorsPanel);
            root.Children.Add(btnHost);
            Content = root;

            UpdateStats();
        }

        private void ShowRoomDetails(ExtractedRoom room)
        {
            _lstDoors.Items.Clear();
            foreach (var door in room.Doors)
            {
                _lstDoors.Items.Add($"  🚪 {door.DoorTag} | {door.WidthMm:0}mm | {door.SwingDirection} | {door.IsFireRated ? "🔥 " + door.FireRating : ""}");
            }
            if (!room.Doors.Any())
                _lstDoors.Items.Add("  (لا توجد أبواب مكتشفة)");
        }

        private void HighlightRoomInDrawing(ExtractedRoom room)
        {
            try
            {
                Document doc = AcadApp.DocumentManager.MdiActiveDocument;
                if (doc == null) return;
                Editor ed = doc.Editor;
                ed.WriteMessage($"\n[Room {room.RoomId}] Centro: ({room.Centroid.X:0}, {room.Centroid.Y:0}) | Area: {room.AreaSqm:0.00} m²");
            }
            catch { }
        }

        private void HighlightSelectedRoomInDwg()
        {
            try
            {
                if (_dgRooms.SelectedItem is RoomReviewItem item)
                {
                    HighlightRoomInDrawing(item.OriginalRoom);
                }
            }
            catch { }
        }

        private void EditSelectedRoom()
        {
            if (_dgRooms.SelectedItem is RoomReviewItem item)
            {
                _dgRooms.CurrentCell = new DataGridCellInfo(_dgRooms.SelectedItem, _dgRooms.Columns[1]);
                _dgRooms.BeginEdit();
            }
        }

        private void DeleteSelectedRoom()
        {
            if (_dgRooms.SelectedItem is RoomReviewItem item)
            {
                var result = MessageBox.Show(
                    $"حذف الغرفة {item.RoomId} ({item.RoomName})؟",
                    "تأكيد الحذف",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question);

                if (result == MessageBoxResult.Yes)
                {
                    _rooms.Remove(item);
                    _extractionResult.Rooms.Remove(item.OriginalRoom);
                    UpdateStats();
                }
            }
        }

        private void UpdateStats()
        {
            int valid = _rooms.Count(r => r.IsValid);
            int invalid = _rooms.Count(r => !r.IsValid);
            double totalArea = _rooms.Where(r => r.IsValid).Sum(r => r.AreaSqm);
            _lblStats.Text = $"✅ {valid} صالحة | ❌ {invalid} تحتاج مراجعة | المساحة: {totalArea:0.0} m²";
        }

        private Button CreateButton(string text, Color bgColor, Action onClick)
        {
            var btn = new Button
            {
                Content = text,
                Height = 32,
                Margin = new Thickness(0, 0, 8, 0),
                Background = new SolidColorBrush(bgColor),
                Foreground = Brushes.White,
                BorderThickness = new Thickness(0),
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Padding = new Thickness(16, 4, 16, 4),
                Cursor = System.Windows.Input.Cursors.Hand
            };
            btn.Click += (s, e) => onClick();
            return btn;
        }

        private Style CreateColumnHeaderStyle()
        {
            var style = new Style(typeof(DataGridColumnHeader));
            style.Setters.Add(new Setter(Control.BackgroundProperty, new SolidColorBrush(Color.FromRgb(32, 38, 48))));
            style.Setters.Add(new Setter(Control.ForegroundProperty, new SolidColorBrush(Color.FromRgb(180, 195, 210))));
            style.Setters.Add(new Setter(Control.FontWeightProperty, FontWeights.Bold));
            style.Setters.Add(new Setter(Control.FontSizeProperty, 11.0));
            style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(8, 4, 8, 4)));
            style.Setters.Add(new Setter(Control.BorderBrushProperty, new SolidColorBrush(Color.FromRgb(50, 58, 72))));
            style.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0, 0, 1, 1)));
            return style;
        }
    }

    // =========================================================================
    //  ViewModel بسيط للغرفة في DataGrid
    // =========================================================================
    public class RoomReviewItem
    {
        public string RoomId { get; set; }
        public string RoomName { get; set; }
        public string RoomType { get; set; }
        public double AreaSqm { get; set; }
        public double Width { get; set; }
        public double Height { get; set; }
        public int NumberOfDoors { get; set; }
        public double DoorTotalWidth { get; set; }
        public bool HasColumns { get; set; }
        public bool IsValid { get; set; }
        public string ValidationMessage { get; set; }
        public double BoundingRadius { get; set; }
        public ExtractedRoom OriginalRoom { get; set; }

        public string WidthDisplay => $"{(int)Width}×{(int)Height}";
        public string HasColumnsDisplay => HasColumns ? "✅" : "—";
        public string IsValidDisplay => IsValid ? "✅" : "⚠️";
    }
}
