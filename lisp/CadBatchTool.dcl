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

cbt_bstat_dlg : dialog {
  label = "长度与闭合面积统计 (BSTAT - AutoLISP)";
  : boxed_column {
    label = "统计汇总";
    : text { key = "sum_cnt"; label = "共统计 0 个对象"; }
    : text { key = "sum_len"; label = "线段总长度: 0.000"; }
    : text { key = "sum_area"; label = "闭合总面积: 0.000"; }
  }

  : row {
    : popup_list { key = "unit"; label = "单位换算:"; width = 32; }
    : popup_list { key = "dec"; label = "小数位:"; width = 14; }
  }

  : boxed_column {
    label = "按图层分类明细";
    : list_box { key = "layers"; width = 62; height = 9; }
  }

  : row {
    : edit_box { key = "height"; label = "写入字高:"; edit_width = 8; }
    : toggle { key = "with_layers"; label = "写入图纸含图层明细"; }
  }

  : row {
    : button { key = "reselect"; label = "重新框选"; width = 12; }
    : button { key = "write_dwg"; label = "写入图纸..."; width = 14; is_default = true; }
    : button { key = "cancel"; label = "关闭"; width = 10; is_cancel = true; }
  }
}

cbt_bclean_dlg : dialog {
  label = "图纸自动清洗 DWG -> DXF -> DWG (BCLEAN - AutoLISP)";
  : boxed_column {
    label = "清洗范围";
    : popup_list { key = "scope"; label = "处理对象:"; width = 46; }
    : row {
      : edit_box { key = "srcdir"; label = "批量文件夹:"; edit_width = 38; }
      : button { key = "browse_src"; label = "浏览..."; width = 10; }
    }
    : toggle { key = "subdirs"; label = "批量文件夹模式时包含子文件夹"; }
  }

  : boxed_column {
    label = "保存方式与目标版本";
    : popup_list { key = "outmode"; label = "保存方式:"; width = 46; }
    : edit_box { key = "suffix"; label = "文件名后缀(默认 _clean):"; edit_width = 16; }
    : row {
      : edit_box { key = "outdir"; label = "指定输出目录:"; edit_width = 36; }
      : button { key = "browse_out"; label = "浏览..."; width = 10; }
    }
    : popup_list { key = "ver"; label = "目标 DWG 版本:"; width = 46; }
  }

  : boxed_column {
    label = "清洗流程选项";
    : toggle { key = "purge"; label = "深度清理冗余对象 (Purge：未用块/图层/样式/RegApps)"; }
    : toggle { key = "audit"; label = "核查并修复图纸错误 (Audit)"; }
    : toggle { key = "del_dxf"; label = "完成后自动删除中间临时 DXF 文件"; }
  }

  spacer;
  ok_cancel;
}
