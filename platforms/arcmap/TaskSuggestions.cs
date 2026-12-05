using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace GisAgent.ArcMap
{
    internal sealed class TaskSuggestions : UserControl
    {
        private readonly Label heading = new Label { Text = "常用分析", ForeColor = SystemColors.GrayText, TextAlign = ContentAlignment.MiddleLeft };
        private readonly Button[] tasks;
        internal event Action<string> Selected;

        private readonly string[,] zhEntries = {
            { "数据健康体检", "请对当前工程图层做一次全面健康体检（坐标系一致性、几何拓扑与字段完整性），如有异常直接给出修复方案。" },
            { "SCI 研究区制图", "请为当前研究区自动符号化配色并导出 300 DPI 的 SCI 论文级研究区图（含经纬网、图例、指北针与公里比例尺）。" },
            { "属性查询与统计", "请检查当前矢量图层字段并做属性统计分析（或生成交互式统计图表）。" },
            { "土地利用转移分析", "请对两期土地利用数据进行对齐检查与转移矩阵统计，并输出交互式桑基图与弦图。" },
            { "栅格重投影", "请检查当前选中栅格的坐标系并高速重投影到目标坐标系，完成后自动加载到地图。" },
            { "按范围裁剪", "请用当前研究区边界裁剪目标图层，自动命名输出并加载到地图。" },
        };
        private readonly string[,] enEntries = {
            { "Data Health Check", "Run a full health check on the active project layers (CRS consistency, geometry topology, fields) and suggest fixes." },
            { "SCI Study Area Map", "Symbolize the active study area and export a 300 DPI SCI-ready map layout (graticule, legend, north arrow, km scale bar)." },
            { "Table Query & Stats", "Inspect the active vector layer fields and run attribute statistics or open interactive charts." },
            { "Land Use Transition", "Align two-period land use data, compute the transition matrix, and generate interactive Sankey & Chord charts." },
            { "Reproject Raster", "Check the selected raster CRS, reproject to the target CRS, and add the output to the map." },
            { "Clip by Boundary", "Clip the target layer by the study area boundary and add the output to the map." },
        };
        private bool english;
        internal void SetEnglish(bool en)
        {
            if (english == en) return;
            english = en;
            heading.Text = en ? "Quick Analysis" : "常用分析";
            var src = en ? enEntries : zhEntries;
            for (var i = 0; i < tasks.Length; i++) tasks[i].Text = src[i, 0];
            Arrange();
        }
        internal TaskSuggestions()
        {
            tasks = Enumerable.Range(0, zhEntries.GetLength(0)).Select(index => {
                var idx = index;
                var button = new TaskButton { Text = zhEntries[idx, 0] };
                button.Click += (_, e) => Selected?.Invoke((english ? enEntries : zhEntries)[idx, 1]);
                return (Button)button;
            }).ToArray();
            Controls.Add(heading); Controls.AddRange(tasks); Arrange();
        }

        private int Columns(int width) => width >= tasks.Max(button => TextRenderer.MeasureText(button.Text, Font).Width + 24) * 2 + 8 ? 2 : 1;
        internal int HeightForWidth(int width)
        {
            var rows = (tasks.Length + Columns(width) - 1) / Columns(width);
            return Font.Height + 8 + rows * (Font.Height + 16) + (rows - 1) * 6;
        }
        private void Arrange()
        {
            if (tasks == null || ClientSize.Width <= 0) return;
            var columns = Columns(ClientSize.Width); var cell = (ClientSize.Width - (columns - 1) * 8) / columns;
            heading.SetBounds(0, 0, ClientSize.Width, Font.Height + 8);
            for (var i = 0; i < tasks.Length; i++) tasks[i].SetBounds(i % columns * (cell + 8), heading.Bottom + i / columns * (Font.Height + 22), cell, Font.Height + 16);
        }
        protected override void OnResize(EventArgs e) { base.OnResize(e); Arrange(); }
        protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); Arrange(); }
        protected override void OnSystemColorsChanged(EventArgs e) { base.OnSystemColorsChanged(e); heading.ForeColor = SystemColors.GrayText; }

        private sealed class TaskButton : Button
        {
            private bool hover;
            internal TaskButton() { FlatStyle = FlatStyle.Flat; FlatAppearance.BorderSize = 0; Cursor = Cursors.Hand; SetStyle(ControlStyles.OptimizedDoubleBuffer, true); }
            protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
            protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
            protected override void OnPaint(PaintEventArgs e)
            {
                e.Graphics.Clear(SystemColors.Window); e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using (var outline = new GraphicsPath()) {
                    var bounds = new Rectangle(1, 1, Math.Max(1, Width - 3), Math.Max(1, Height - 3)); const int diameter = 12;
                    outline.AddArc(bounds.Left, bounds.Top, diameter, diameter, 180, 90); outline.AddArc(bounds.Right - diameter, bounds.Top, diameter, diameter, 270, 90);
                    outline.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90); outline.AddArc(bounds.Left, bounds.Bottom - diameter, diameter, diameter, 90, 90); outline.CloseFigure();
                    using (var fill = new SolidBrush(hover ? SystemColors.Control : SystemColors.Window)) e.Graphics.FillPath(fill, outline);
                    using (var pen = new Pen(SystemInformation.HighContrast ? SystemColors.WindowText : SystemColors.ControlLight)) e.Graphics.DrawPath(pen, outline);
                }
                TextRenderer.DrawText(e.Graphics, Text, Font, new Rectangle(10, 0, Width - 20, Height), Enabled ? SystemColors.WindowText : SystemColors.GrayText,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(e.Graphics, new Rectangle(5, 5, Width - 10, Height - 10));
            }
        }
    }
}
