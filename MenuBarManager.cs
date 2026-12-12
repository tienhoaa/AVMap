using System;
using Autodesk.AutoCAD.ApplicationServices;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace AVMap
{
    /// <summary>
    /// Quản lý Classic Menu Bar ("AVMap") trên thanh menu ngang của AutoCAD
    /// (dành cho người dùng tắt Ribbon / bật MENUBAR = 1 / AutoCAD Classic).
    /// </summary>
    public static class MenuBarManager
    {
        private const string MenuTitle = "AVMap";
        private static bool _idleHooked = false;

        private struct MenuEntry
        {
            public string Label;
            public string Command;
            public bool IsSeparator;

            public static MenuEntry Item(string label, string command) =>
                new MenuEntry { Label = label, Command = command, IsSeparator = false };

            public static MenuEntry Sep() =>
                new MenuEntry { IsSeparator = true };
        }

        private static readonly MenuEntry[] Entries = new[]
        {
            MenuEntry.Item("Hệ Tọa Độ VN-2000 (AVCRS)", "AVCRS"),
            MenuEntry.Sep(),
            MenuEntry.Item("Bật Bản Đồ Nền Realtime (AVMAPON)", "AVMAPON"),
            MenuEntry.Item("Tắt / Ẩn Bản Đồ Nền (AVMAPOFF)", "AVMAPOFF"),
            MenuEntry.Item("Làm Mới Bản Đồ Nền (AVREFRESH)", "AVREFRESH"),
            MenuEntry.Item("Chọn Loại Bản Đồ (AVMAPTYPE)", "AVMAPTYPE"),
            MenuEntry.Sep(),
            MenuEntry.Item("Quét Vùng Bình Đồ 4K/8K (AVCAPTUREBOX)", "AVCAPTUREBOX"),
            MenuEntry.Item("Chụp Khung Nhìn Hiện Tại (AVCAPTURE)", "AVCAPTURE"),
            MenuEntry.Item("Bóc Tách Bình Đồ Vector (AVGETVECTORDATA)", "AVGETVECTORDATA"),
            MenuEntry.Item("Tạo Đường Đồng Mức DEM (AVCONTOUR)", "AVCONTOUR"),
            MenuEntry.Item("Chèn Ảnh Bay Chụp / Ortho (AVINSERTORTHO)", "AVINSERTORTHO"),
            MenuEntry.Item("Chèn Ảnh Khảo Sát GPS (AVCHENANHKS)", "AVCHENANHKS"),
            MenuEntry.Sep(),
            MenuEntry.Item("Google Street View 360° (AVSTREETVIEW)", "AVSTREETVIEW"),
            MenuEntry.Item("Bật/Tắt Lưới Đường Street View (AVSV)", "AVSV"),
            MenuEntry.Sep(),
            MenuEntry.Item("Xuất KMZ Google Earth (AVEXPORTKMZ)", "AVEXPORTKMZ"),
            MenuEntry.Item("Nhập KMZ Vào CAD (AVIMPORTKMZ)", "AVIMPORTKMZ"),
            MenuEntry.Sep(),
            MenuEntry.Item("Bật/Tắt Tự Khởi Động Cùng CAD (AVSTARTUP)", "AVSTARTUP"),
            MenuEntry.Item("Dọn Rác Bộ Đệm & XREF (AVCLEAN)", "AVCLEAN"),
            MenuEntry.Item("Dọn Sạch XREF Rác (AVCLEANXR)", "AVCLEANXR"),
            MenuEntry.Item("Sửa Lỗi Hộp Thoại File (AVFIX)", "AVFIX"),
            MenuEntry.Item("Hiện Lại Thanh Ribbon AVMap (AVRIBBON)", "AVRIBBON"),
            MenuEntry.Item("Kiểm Tra Cập Nhật (AVUPDATE)", "AVUPDATE"),
            MenuEntry.Item("Hướng Dẫn Sử Dụng (AVHELP)", "AVHELP")
        };

        /// <summary>
        /// Khởi tạo Classic Menu Bar an toàn trên sự kiện Idle đầu tiên
        /// để đảm bảo AcadApplication và MenuGroups đã sẵn sàng.
        /// </summary>
        public static void InitializeMenuBar()
        {
            try
            {
                if (_idleHooked) return;
                _idleHooked = true;
                AcadApp.Idle -= OnFirstIdle;
                AcadApp.Idle += OnFirstIdle;
            }
            catch { }
        }

        private static void OnFirstIdle(object sender, EventArgs e)
        {
            try
            {
                AcadApp.Idle -= OnFirstIdle;
                _idleHooked = false;
                ShowMenuBar(false);
            }
            catch { }
        }

        /// <summary>
        /// Tạo mới hoặc nạp lại menu "AVMap" lên thanh MenuBar ngang.
        /// Khi forceEnableMenuBarVar=false (tự động lúc khởi động), chỉ bật MENUBAR=1
        /// nếu phát hiện Ribbon đang tắt (RIBBONSTATE == 0).
        /// </summary>
        public static void ShowMenuBar(bool forceEnableMenuBarVar)
        {
            try
            {
                if (forceEnableMenuBarVar)
                {
                    try { AcadApp.SetSystemVariable("MENUBAR", 1); } catch { }
                }
                else if (IsRibbonHidden())
                {
                    try { AcadApp.SetSystemVariable("MENUBAR", 1); } catch { }
                }

                dynamic acadApp = AcadApp.AcadApplication;
                if (acadApp == null) return;

                dynamic menuGroups = acadApp.MenuGroups;
                dynamic menuBar = acadApp.MenuBar;
                if (menuGroups == null || menuBar == null) return;

                int groupCount = (int)menuGroups.Count;
                if (groupCount == 0) return;

                RemoveFromMenuBarInternal(menuBar);

                dynamic mainGroup = menuGroups.Item(0);
                dynamic popupMenu = FindOrCreatePopupMenu(mainGroup);
                if (popupMenu == null) return;

                PopulateMenu(popupMenu);
                InsertBeforeHelp(popupMenu, menuBar);

                if (forceEnableMenuBarVar)
                {
                    var ed = AcadApp.DocumentManager.MdiActiveDocument?.Editor;
                    ed?.WriteMessage("\n[AVMap] Đã bật Classic Menu Bar (AVMap) trên thanh menu ngang (MENUBAR = 1).\n");
                }
            }
            catch { }
        }

        /// <summary>
        /// Gỡ bỏ menu "AVMap" khỏi thanh MenuBar khi gỡ/tắt plugin.
        /// </summary>
        public static void RemoveMenuBar()
        {
            try
            {
                dynamic acadApp = AcadApp.AcadApplication;
                if (acadApp == null) return;

                dynamic menuBar = acadApp.MenuBar;
                if (menuBar != null)
                {
                    RemoveFromMenuBarInternal(menuBar);
                }
            }
            catch { }
        }

        private static bool IsRibbonHidden()
        {
            try
            {
                object val = AcadApp.GetSystemVariable("RIBBONSTATE");
                if (val != null && Convert.ToInt32(val) == 0)
                {
                    return true;
                }
            }
            catch { }

            try
            {
                var ribbon = Autodesk.Windows.ComponentManager.Ribbon;
                if (ribbon != null && !ribbon.IsVisible)
                {
                    return true;
                }
            }
            catch { }

            return false;
        }

        private static string NormalizeMenuName(string name)
        {
            if (string.IsNullOrEmpty(name)) return string.Empty;
            return name.Replace("&", "").Trim();
        }

        private static bool IsAvMapMenu(dynamic menu)
        {
            try
            {
                string noMnemonic = NormalizeMenuName((string)menu.NameNoMnemonic);
                if (noMnemonic.Equals(MenuTitle, StringComparison.OrdinalIgnoreCase)) return true;
            }
            catch { }

            try
            {
                string rawName = NormalizeMenuName((string)menu.Name);
                if (rawName.Equals(MenuTitle, StringComparison.OrdinalIgnoreCase)) return true;
            }
            catch { }

            return false;
        }

        private static void RemoveFromMenuBarInternal(dynamic menuBar)
        {
            try
            {
                int count = (int)menuBar.Count;
                for (int i = count - 1; i >= 0; i--)
                {
                    try
                    {
                        dynamic item = menuBar.Item(i);
                        if (item != null && IsAvMapMenu(item))
                        {
                            item.RemoveFromMenuBar();
                        }
                    }
                    catch { }
                }
            }
            catch { }
        }

        private static dynamic FindOrCreatePopupMenu(dynamic menuGroup)
        {
            dynamic menus = menuGroup.Menus;
            if (menus == null) return null;

            int count = (int)menus.Count;
            for (int i = 0; i < count; i++)
            {
                try
                {
                    dynamic existing = menus.Item(i);
                    if (existing != null && IsAvMapMenu(existing))
                    {
                        try
                        {
                            if ((bool)existing.OnMenuBar)
                            {
                                existing.RemoveFromMenuBar();
                            }
                        }
                        catch { }

                        int safety = 200;
                        while ((int)existing.Count > 0 && safety-- > 0)
                        {
                            existing.Item(0).Delete();
                        }
                        return existing;
                    }
                }
                catch { }
            }

            return menus.Add(MenuTitle);
        }

        private static void PopulateMenu(dynamic popupMenu)
        {
            foreach (var entry in Entries)
            {
                int idx = (int)popupMenu.Count;
                if (entry.IsSeparator)
                {
                    popupMenu.AddSeparator(idx);
                }
                else
                {
                    popupMenu.AddMenuItem(idx, entry.Label, "\x03\x03" + entry.Command + " ");
                }
            }
        }

        private static void InsertBeforeHelp(dynamic popupMenu, dynamic menuBar)
        {
            int barCount = (int)menuBar.Count;
            int insertIndex = barCount;

            for (int i = 0; i < barCount; i++)
            {
                try
                {
                    dynamic barItem = menuBar.Item(i);
                    string mName = string.Empty;
                    try { mName = NormalizeMenuName((string)barItem.NameNoMnemonic); } catch { }
                    if (string.IsNullOrEmpty(mName))
                    {
                        try { mName = NormalizeMenuName((string)barItem.Name); } catch { }
                    }

                    if (mName.Equals("Help", StringComparison.OrdinalIgnoreCase) ||
                        mName.Equals("Trợ giúp", StringComparison.OrdinalIgnoreCase) ||
                        mName.Equals("?", StringComparison.OrdinalIgnoreCase))
                    {
                        insertIndex = i;
                        break;
                    }
                }
                catch { }
            }

            try
            {
                popupMenu.InsertInMenuBar(insertIndex);
            }
            catch
            {
                try { popupMenu.InsertInMenuBar(barCount); } catch { }
            }
        }
    }
}
