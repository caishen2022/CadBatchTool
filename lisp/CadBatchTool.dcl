// CadBatchTool.dcl - Compatible with AutoCAD 2004-2024
// Provides dialogs for BPLOT (Universal Rectangle Batch Plot) and BNUM (Point-by-Point Batch Numbering)

cbt_bplot_dlg : dialog {
  label = "CAD 通用批量打印 (BPLOT - AutoLISP)";
  : text { key = "info_frames"; label = "已识别矩形图框: 0 个"; }

  : boxed_column {
    label = "打印设备与比例设置";
    : row {
      : popup_list { key = "mode"; label = "输出方式:"; width = 22; }
      : popup_list { key = "sort"; label = "排序方向:"; width = 28; }
    }
    : popup_list { key = "device"; label = "打印设备:"; width = 52; }
    : row {
      : popup_list { key = "scale_mode"; label = "比例策略:"; width = 26; }
      : popup_list { key = "ctb"; label = "样式(CTB):"; width = 26; }
    }
    : popup_list { key = "paper"; label = "打印纸张:"; width = 52; }
  }

  : boxed_column {
    label = "PDF 输出目录与编号命名（实体打印机直打时忽略）";
    : edit_box { key = "outdir"; label = "输出目录:"; edit_width = 44; }
    : row {
      : edit_box { key = "prefix"; label = "前缀:"; edit_width = 8; }
      : edit_box { key = "start"; label = "起始:"; edit_width = 6; }
      : popup_list { key = "dir"; label = "方向:"; width = 12; }
    }
    : row {
      : edit_box { key = "step"; label = "步长:"; edit_width = 6; }
      : edit_box { key = "pad"; label = "补零位数:"; edit_width = 6; }
      : edit_box { key = "suffix"; label = "后缀:"; edit_width = 8; }
    }
    : text { key = "preview"; label = "文件名示例: 001.pdf -> 002.pdf"; }
  }

  spacer;
  ok_cancel;
}

cbt_bnum_dlg : dialog {
  label = "逐点批量编号 (BNUM - AutoLISP)";
  : boxed_column {
    label = "编号规则";
    : row {
      : edit_box { key = "start"; label = "起始值:"; edit_width = 8; }
      : popup_list { key = "dir"; label = "方向:"; width = 14; }
    }
    : row {
      : edit_box { key = "step"; label = "步长:"; edit_width = 8; }
      : edit_box { key = "pad"; label = "补零位数(0=无):"; edit_width = 8; }
    }
    : row {
      : edit_box { key = "prefix"; label = "前缀:"; edit_width = 10; }
      : edit_box { key = "suffix"; label = "后缀:"; edit_width = 10; }
    }
  }

  : boxed_column {
    label = "文字与外框样式";
    : row {
      : edit_box { key = "height"; label = "字高:"; edit_width = 12; }
      : button { key = "pick_h"; label = "图中量取"; width = 12; }
    }
    : popup_list { key = "frame"; label = "外框样式:"; width = 28; }
  }

  : text { key = "preview"; label = "编号预览: 001 -> 002 -> 003"; }
  spacer;
  ok_cancel;
}

cbt_bcoord_dlg : dialog {
  label = "坐标引线标注 (BCOORD - AutoLISP)";
  : boxed_column {
    label = "坐标系与数值格式";
    : popup_list { key = "axis_mode"; label = "坐标模式:"; width = 42; }
    : row {
      : popup_list { key = "coord_src"; label = "坐标来源:"; width = 20; }
      : popup_list { key = "decimals"; label = "小数位数:"; width = 18; }
    }
    : row {
      : edit_box { key = "unit_scale"; label = "单位系数(1=原值,0.001=mm转m):"; edit_width = 10; }
    }
    : row {
      : edit_box { key = "xprefix"; label = "上行前缀:"; edit_width = 8; }
      : edit_box { key = "yprefix"; label = "下行前缀:"; edit_width = 8; }
    }
  }

  : boxed_column {
    label = "引线与文字样式";
    : row {
      : edit_box { key = "height"; label = "字高:"; edit_width = 12; }
      : button { key = "pick_h"; label = "图中量取"; width = 12; }
    }
    : popup_list { key = "start_style"; label = "起点样式:"; width = 28; }
  }

  : text { key = "preview"; label = "预览: X=500123.456 / Y=3123456.789"; }
  spacer;
  ok_cancel;
}
