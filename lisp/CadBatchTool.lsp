;;; ============================================================================
;;; CadBatchTool.lsp
;;; 兼容 AutoCAD 2004 - 2024 全版本的通用批量打印 (BPLOT) 与逐点批量编号 (BNUM)
;;;
;;; 加载方法：在 AutoCAD 中输入 APPLOAD (AP)，选择本文件加载即可。
;;; 核心命令：
;;;   BPLOT - 通用批量打印：框选自动识别闭合多段线 / 四直线矩形 / 块参照外框，
;;;           支持自动匹配标准比例或布满图纸(Fit)，支持实体打印机直打与 PDF 输出，
;;;           PDF 文件支持自定义起始值、递增/递减、步长、补零、前后缀命名。
;;;   BNUM  - 逐点批量编号：支持自定义起始值、递增/递减、步长、补零、前后缀、
;;;           字高(含图中量取)与外框(无框/圆圈/方框)，逐点点击放置并支持撤销(U)。
;;; ============================================================================

(vl-load-com)

;;; ---- 全局会话记忆参数 ----
(if (not *cbt-bnum-prefix*) (setq *cbt-bnum-prefix* ""))
(if (not *cbt-bnum-suffix*) (setq *cbt-bnum-suffix* ""))
(if (not *cbt-bnum-start*)  (setq *cbt-bnum-start*  1))
(if (not *cbt-bnum-step*)   (setq *cbt-bnum-step*   1))
(if (not *cbt-bnum-desc*)   (setq *cbt-bnum-desc*   0)) ; 0=递增, 1=递减
(if (not *cbt-bnum-pad*)    (setq *cbt-bnum-pad*    3))
(if (not *cbt-bnum-height*) (setq *cbt-bnum-height* 3.0))
(if (not *cbt-bnum-frame*)  (setq *cbt-bnum-frame*  0)) ; 0=无框, 1=圆圈, 2=方框

(if (not *cbt-plot-mode*)       (setq *cbt-plot-mode*       0)) ; 0=PDF, 1=实体打印机
(if (not *cbt-plot-sort*)       (setq *cbt-plot-sort*       0)) ; 0=从左到右从上到下, 1=从上到下从左到右
(if (not *cbt-plot-scale-mode*) (setq *cbt-plot-scale-mode* 0)) ; 0=自动匹配标准比例, 1=布满图纸(Fit)
(if (not *cbt-plot-device*)     (setq *cbt-plot-device*     ""))
(if (not *cbt-plot-paper*)      (setq *cbt-plot-paper*      ""))
(if (not *cbt-plot-ctb*)        (setq *cbt-plot-ctb*        "monochrome.ctb"))
(if (not *cbt-plot-outdir*)     (setq *cbt-plot-outdir*     ""))
(if (not *cbt-plot-prefix*)     (setq *cbt-plot-prefix*     ""))
(if (not *cbt-plot-suffix*)     (setq *cbt-plot-suffix*     ""))
(if (not *cbt-plot-start*)      (setq *cbt-plot-start*      1))
(if (not *cbt-plot-step*)       (setq *cbt-plot-step*       1))
(if (not *cbt-plot-desc*)       (setq *cbt-plot-desc*       0))
(if (not *cbt-plot-pad*)        (setq *cbt-plot-pad*        3))

(if (not *cbt-coord-axis*)      (setq *cbt-coord-axis*      0)) ; 0=CAD原生XY, 1=测量坐标XY互换
(if (not *cbt-coord-src*)       (setq *cbt-coord-src*       0)) ; 0=WCS, 1=UCS
(if (not *cbt-coord-scale*)     (setq *cbt-coord-scale*     1.0))
(if (not *cbt-coord-dec*)       (setq *cbt-coord-dec*       3))
(if (not *cbt-coord-xpre*)      (setq *cbt-coord-xpre*      "X="))
(if (not *cbt-coord-ypre*)      (setq *cbt-coord-ypre*      "Y="))
(if (not *cbt-coord-height*)    (setq *cbt-coord-height*    300.0))
(if (not *cbt-coord-start*)     (setq *cbt-coord-start*     0)) ; 0=实心箭头, 1=实心圆点, 2=无

(if (not *cbt-stat-unit*)       (setq *cbt-stat-unit*       0)) ; 0=原值, 1=mm->m, 2=cm->m
(if (not *cbt-stat-dec*)        (setq *cbt-stat-dec*        3))
(if (not *cbt-stat-height*)     (setq *cbt-stat-height*     3.0))
(if (not *cbt-stat-with-lay*)   (setq *cbt-stat-with-lay*   0))

(if (not *cbt-clean-scope*)     (setq *cbt-clean-scope*     0)) ; 0=当前图纸, 1=文件夹批量
(if (not *cbt-clean-srcdir*)    (setq *cbt-clean-srcdir*    ""))
(if (not *cbt-clean-subdirs*)   (setq *cbt-clean-subdirs*   0))
(if (not *cbt-clean-outmode*)   (setq *cbt-clean-outmode*   0)) ; 0=原目录加后缀, 1=覆盖(先备份), 2=指定目录
(if (not *cbt-clean-suffix*)    (setq *cbt-clean-suffix*    "_clean"))
(if (not *cbt-clean-outdir*)    (setq *cbt-clean-outdir*    ""))
(if (not *cbt-clean-ver*)       (setq *cbt-clean-ver*       0)) ; 0=2004, 1=2007, 2=2010, 3=2013, 4=2018
(if (not *cbt-clean-purge*)     (setq *cbt-clean-purge*     1))
(if (not *cbt-clean-audit*)     (setq *cbt-clean-audit*     1))
(if (not *cbt-clean-deldxf*)    (setq *cbt-clean-deldxf*    1))

;;; ============================================================================
;;; 公共工具函数
;;; ============================================================================

(defun cbt:pad-int (n digits / neg s)
  (setq neg (< n 0))
  (setq s (itoa (abs n)))
  (if (and digits (> digits 0))
    (while (< (strlen s) digits)
      (setq s (strcat "0" s))
    )
  )
  (if neg (strcat "-" s) s)
)

(defun cbt:format-num (idx prefix suffix start step desc pad / val)
  (setq step (max 1 step))
  (setq val (if (= desc 1) (- start (* idx step)) (+ start (* idx step))))
  (strcat prefix (cbt:pad-int val pad) suffix)
)

(defun cbt:preview-seq (prefix suffix start step desc pad ext)
  (strcat
    (cbt:format-num 0 prefix suffix start step desc pad) ext
    " -> "
    (cbt:format-num 1 prefix suffix start step desc pad) ext
    " -> "
    (cbt:format-num 2 prefix suffix start step desc pad) ext
  )
)

(defun cbt:sanitize-filename (name / bad i ch out)
  (setq bad '("\\" "/" ":" "*" "?" "\"" "<" ">" "|"))
  (setq out "" i 1)
  (while (<= i (strlen name))
    (setq ch (substr name i 1))
    (if (member ch bad)
      (setq out (strcat out "_"))
      (setq out (strcat out ch))
    )
    (setq i (1+ i))
  )
  out
)

(defun cbt:ensure-trailing-slash (dir)
  (if (and dir (> (strlen dir) 0))
    (if (or (= (substr dir (strlen dir)) "\\") (= (substr dir (strlen dir)) "/"))
      dir
      (strcat dir "\\")
    )
    ""
  )
)

;;; 如果同目录找不到 CadBatchTool.dcl，则在临时目录自动写出内置 DCL，确保单文件即装即用
(defun cbt:ensure-dcl (/ found tmp fp)
  (setq found (findfile "CadBatchTool.dcl"))
  (if found
    found
    (progn
      (setq tmp (vl-filename-mktemp "CadBatchTool" nil ".dcl"))
      (setq fp (open tmp "w"))
      (foreach line
        '(
          "cbt_bplot_dlg : dialog {"
          "  label = \"CAD Universal Batch Plot (BPLOT)\";"
          "  : text { key = \"info_frames\"; label = \"Frames: 0\"; }"
          "  : boxed_column {"
          "    label = \"Plot Device & Scale\";"
          "    : row {"
          "      : popup_list { key = \"mode\"; label = \"Output:\"; width = 22; }"
          "      : popup_list { key = \"sort\"; label = \"Sort:\"; width = 28; }"
          "    }"
          "    : popup_list { key = \"device\"; label = \"Device:\"; width = 52; }"
          "    : row {"
          "      : popup_list { key = \"scale_mode\"; label = \"Scale Mode:\"; width = 26; }"
          "      : popup_list { key = \"ctb\"; label = \"CTB:\"; width = 26; }"
          "    }"
          "    : popup_list { key = \"paper\"; label = \"Paper:\"; width = 52; }"
          "  }"
          "  : boxed_column {"
          "    label = \"PDF Directory & Numbering Rule\";"
          "    : edit_box { key = \"outdir\"; label = \"Folder:\"; edit_width = 44; }"
          "    : row {"
          "      : edit_box { key = \"prefix\"; label = \"Prefix:\"; edit_width = 8; }"
          "      : edit_box { key = \"start\"; label = \"Start:\"; edit_width = 6; }"
          "      : popup_list { key = \"dir\"; label = \"Order:\"; width = 12; }"
          "    }"
          "    : row {"
          "      : edit_box { key = \"step\"; label = \"Step:\"; edit_width = 6; }"
          "      : edit_box { key = \"pad\"; label = \"ZeroPad:\"; edit_width = 6; }"
          "      : edit_box { key = \"suffix\"; label = \"Suffix:\"; edit_width = 8; }"
          "    }"
          "    : text { key = \"preview\"; label = \"Preview: 001.pdf -> 002.pdf\"; }"
          "  }"
          "  spacer;"
          "  ok_cancel;"
          "}"
          "cbt_bnum_dlg : dialog {"
          "  label = \"Batch Numbering (BNUM)\";"
          "  : boxed_column {"
          "    label = \"Numbering Rule\";"
          "    : row {"
          "      : edit_box { key = \"start\"; label = \"Start:\"; edit_width = 8; }"
          "      : popup_list { key = \"dir\"; label = \"Order:\"; width = 14; }"
          "    }"
          "    : row {"
          "      : edit_box { key = \"step\"; label = \"Step:\"; edit_width = 8; }"
          "      : edit_box { key = \"pad\"; label = \"ZeroPad(0=None):\"; edit_width = 8; }"
          "    }"
          "    : row {"
          "      : edit_box { key = \"prefix\"; label = \"Prefix:\"; edit_width = 10; }"
          "      : edit_box { key = \"suffix\"; label = \"Suffix:\"; edit_width = 10; }"
          "    }"
          "  }"
          "  : boxed_column {"
          "    label = \"Text & Frame Style\";"
          "    : row {"
          "      : edit_box { key = \"height\"; label = \"Height:\"; edit_width = 12; }"
          "      : button { key = \"pick_h\"; label = \"Pick 2 Pts\"; width = 12; }"
          "    }"
          "    : popup_list { key = \"frame\"; label = \"Frame:\"; width = 28; }"
          "  }"
          "  : text { key = \"preview\"; label = \"Preview: 001 -> 002 -> 003\"; }"
          "  spacer;"
          "  ok_cancel;"
          "}"
          "cbt_bcoord_dlg : dialog {"
          "  label = \"Coordinate Leader (BCOORD)\";"
          "  : boxed_column {"
          "    label = \"Coordinate & Format\";"
          "    : popup_list { key = \"axis_mode\"; label = \"Axis Mode:\"; width = 42; }"
          "    : row {"
          "      : popup_list { key = \"coord_src\"; label = \"Source:\"; width = 20; }"
          "      : popup_list { key = \"decimals\"; label = \"Decimals:\"; width = 18; }"
          "    }"
          "    : edit_box { key = \"unit_scale\"; label = \"Unit Scale (1 or 0.001):\"; edit_width = 10; }"
          "    : row {"
          "      : edit_box { key = \"xprefix\"; label = \"Top Prefix:\"; edit_width = 8; }"
          "      : edit_box { key = \"yprefix\"; label = \"Bot Prefix:\"; edit_width = 8; }"
          "    }"
          "  }"
          "  : boxed_column {"
          "    label = \"Leader & Text Style\";"
          "    : row {"
          "      : edit_box { key = \"height\"; label = \"Height:\"; edit_width = 12; }"
          "      : button { key = \"pick_h\"; label = \"Pick 2 Pts\"; width = 12; }"
          "    }"
          "    : popup_list { key = \"start_style\"; label = \"Start Style:\"; width = 28; }"
          "  }"
          "  : text { key = \"preview\"; label = \"Preview: X=500123.456 / Y=3123456.789\"; }"
          "  spacer;"
          "  ok_cancel;"
          "}"
          "cbt_bstat_dlg : dialog {"
          "  label = \"Length & Area Statistics (BSTAT)\";"
          "  : boxed_column {"
          "    label = \"Summary\";"
          "    : text { key = \"sum_cnt\"; label = \"Objects: 0\"; }"
          "    : text { key = \"sum_len\"; label = \"Total Length: 0.000\"; }"
          "    : text { key = \"sum_area\"; label = \"Closed Area: 0.000\"; }"
          "  }"
          "  : row {"
          "    : popup_list { key = \"unit\"; label = \"Unit:\"; width = 32; }"
          "    : popup_list { key = \"dec\"; label = \"Decimals:\"; width = 14; }"
          "  }"
          "  : boxed_column {"
          "    label = \"By Layer\";"
          "    : list_box { key = \"layers\"; width = 62; height = 9; }"
          "  }"
          "  : row {"
          "    : edit_box { key = \"height\"; label = \"Text H:\"; edit_width = 8; }"
          "    : toggle { key = \"with_layers\"; label = \"Include layer list\"; }"
          "  }"
          "  : row {"
          "    : button { key = \"reselect\"; label = \"Reselect\"; width = 12; }"
          "    : button { key = \"write_dwg\"; label = \"Write to CAD\"; width = 14; is_default = true; }"
          "    : button { key = \"cancel\"; label = \"Close\"; width = 10; is_cancel = true; }"
          "  }"
          "}"
          "cbt_bclean_dlg : dialog {"
          "  label = \"Drawing Clean DWG -> DXF -> DWG (BCLEAN)\";"
          "  : boxed_column {"
          "    label = \"Target Scope\";"
          "    : popup_list { key = \"scope\"; label = \"Scope:\"; width = 46; }"
          "    : row {"
          "      : edit_box { key = \"srcdir\"; label = \"Batch Folder:\"; edit_width = 38; }"
          "      : button { key = \"browse_src\"; label = \"Browse...\"; width = 10; }"
          "    }"
          "    : toggle { key = \"subdirs\"; label = \"Include Subfolders\"; }"
          "  }"
          "  : boxed_column {"
          "    label = \"Output & Target Version\";"
          "    : popup_list { key = \"outmode\"; label = \"Save Mode:\"; width = 46; }"
          "    : edit_box { key = \"suffix\"; label = \"Suffix (default _clean):\"; edit_width = 16; }"
          "    : row {"
          "      : edit_box { key = \"outdir\"; label = \"Output Folder:\"; edit_width = 36; }"
          "      : button { key = \"browse_out\"; label = \"Browse...\"; width = 10; }"
          "    }"
          "    : popup_list { key = \"ver\"; label = \"Target DWG:\"; width = 46; }"
          "  }"
          "  : boxed_column {"
          "    label = \"Clean Options\";"
          "    : toggle { key = \"purge\"; label = \"Deep Purge (unused blocks/layers/styles/RegApps)\"; }"
          "    : toggle { key = \"audit\"; label = \"Audit & Fix Errors\"; }"
          "    : toggle { key = \"del_dxf\"; label = \"Delete Temp DXF After Clean\"; }"
          "  }"
          "  spacer;"
          "  ok_cancel;"
          "}"
        )
        (write-line line fp)
      )
      (close fp)
      tmp
    )
  )
)

;;; ============================================================================
;;; 矩形图框识别引擎：闭合多段线 + 四直线围成矩形 + 块参照外框
;;; 返回矩形列表，每项格式：(list minX minY maxX maxY)
;;; ============================================================================

(defun cbt:lwpoly-to-rect (ent / ed closed pts bulges p0 p1 p2 p3 d01 d12 d23 d30 diag1 diag2 xs ys)
  (setq ed (entget ent))
  (setq closed (= (logand (cdr (assoc 70 ed)) 1) 1))
  (setq pts '() bulges '())
  (foreach item ed
    (cond
      ((= (car item) 10) (setq pts (cons (cdr item) pts)))
      ((= (car item) 42) (setq bulges (cons (cdr item) bulges)))
    )
  )
  (setq pts (reverse pts))
  ;; 排除带圆弧的多段线
  (if (vl-some '(lambda (b) (> (abs b) 1e-4)) bulges)
    nil
    (progn
      ;; 5点且首尾重合视为闭合4点矩形
      (if (and (= (length pts) 5) (< (distance (car pts) (last pts)) 1e-3))
        (progn
          (setq pts (list (nth 0 pts) (nth 1 pts) (nth 2 pts) (nth 3 pts)))
          (setq closed T)
        )
      )
      (if (and closed (= (length pts) 4))
        (progn
          (setq p0 (nth 0 pts) p1 (nth 1 pts) p2 (nth 2 pts) p3 (nth 3 pts))
          (setq d01 (distance p0 p1) d12 (distance p1 p2)
                d23 (distance p2 p3) d30 (distance p3 p0)
                diag1 (distance p0 p2) diag2 (distance p1 p3))
          ;; 对边相等且对角线相等 -> 矩形
          (if (and (> d01 1.0) (> d12 1.0)
                   (<= (abs (- d01 d23)) (* 0.01 (max d01 d23)))
                   (<= (abs (- d12 d30)) (* 0.01 (max d12 d30)))
                   (<= (abs (- diag1 diag2)) (* 0.01 (max diag1 diag2))))
            (progn
              (setq xs (mapcar 'car pts) ys (mapcar 'cadr pts))
              (list (apply 'min xs) (apply 'min ys) (apply 'max xs) (apply 'max ys))
            )
            nil
          )
        )
        nil
      )
    )
  )
)

;;; 从水平线列表和垂直线列表中配对四条直线围成的矩形
(defun cbt:find-four-line-rects (lines / hlines vlines seg p1 p2 x1 y1 x2 y2 tol rects h1 h2 v1 v2 lx rx by ty)
  (setq hlines '() vlines '() rects '())
  (foreach seg lines
    (setq p1 (car seg) p2 (cadr seg))
    (setq x1 (car p1) y1 (cadr p1) x2 (car p2) y2 (cadr p2))
    (if (> (distance p1 p2) 1.0)
      (cond
        ((<= (abs (- y1 y2)) (* 0.005 (abs (- x1 x2))))
          (setq hlines (cons (list (min x1 x2) (max x1 x2) (* 0.5 (+ y1 y2))) hlines))
        )
        ((<= (abs (- x1 x2)) (* 0.005 (abs (- y1 y2))))
          (setq vlines (cons (list (* 0.5 (+ x1 x2)) (min y1 y2) (max y1 y2)) vlines))
        )
      )
    )
  )
  ;; 遍历水平线段对，寻找首尾对齐的左右垂直线段
  (while hlines
    (setq h1 (car hlines) hlines (cdr hlines))
    (foreach h2 hlines
      (setq lx (car h1) rx (cadr h1))
      (setq tol (max 0.5 (* 0.005 (- rx lx))))
      (if (and (<= (abs (- lx (car h2))) tol)
               (<= (abs (- rx (cadr h2))) tol)
               (> (abs (- (caddr h1) (caddr h2))) 1.0))
        (progn
          (setq by (min (caddr h1) (caddr h2))
                ty (max (caddr h1) (caddr h2)))
          (setq v1 nil v2 nil)
          (foreach v vlines
            (if (and (<= (abs (- (cadr v) by)) tol)
                     (<= (abs (- (caddr v) ty)) tol))
              (cond
                ((<= (abs (- (car v) lx)) tol) (setq v1 v))
                ((<= (abs (- (car v) rx)) tol) (setq v2 v))
              )
            )
          )
          (if (and v1 v2)
            (setq rects (cons (list lx by rx ty) rects))
          )
        )
      )
    )
  )
  rects
)

(defun cbt:block-to-rect (ent / obj minp maxp p1 p2 w h)
  (setq obj (vlax-ename->vla-object ent))
  (if (not (vl-catch-all-error-p
             (vl-catch-all-apply 'vla-getboundingbox (list obj 'minp 'maxp))))
    (progn
      (setq p1 (vlax-safearray->list minp)
            p2 (vlax-safearray->list maxp))
      (setq w (- (car p2) (car p1))
            h (- (cadr p2) (cadr p1)))
      (if (and (> w 10.0) (> h 10.0))
        (list (car p1) (cadr p1) (car p2) (cadr p2))
        nil
      )
    )
    nil
  )
)

(defun cbt:rect-area (r)
  (* (max 0.0 (- (nth 2 r) (nth 0 r)))
     (max 0.0 (- (nth 3 r) (nth 1 r))))
)

(defun cbt:rect-contains (outer inner / tol)
  (setq tol (* 0.005 (max (- (nth 2 outer) (nth 0 outer)) (- (nth 3 outer) (nth 1 outer)))))
  (and (>= (nth 0 inner) (- (nth 0 outer) tol))
       (>= (nth 1 inner) (- (nth 1 outer) tol))
       (<= (nth 2 inner) (+ (nth 2 outer) tol))
       (<= (nth 3 inner) (+ (nth 3 outer) tol)))
)

;;; 去重并去除完全嵌套在其他更大图框内的子矩形
(defun cbt:filter-rects (rects / sorted kept r)
  (setq sorted (vl-sort rects '(lambda (a b) (> (cbt:rect-area a) (cbt:rect-area b)))))
  (setq kept '())
  (foreach r sorted
    (if (not (vl-some '(lambda (k) (cbt:rect-contains k r)) kept))
      (setq kept (cons r kept))
    )
  )
  (reverse kept)
)

;;; 空间排序：sortMode 0=先左到右再上到下（分行），1=先上到下再左到右（分列）
(defun cbt:sort-rects (rects sortMode / avgH avgW rowTol colTol)
  (if (<= (length rects) 1)
    rects
    (progn
      (setq avgH (/ (apply '+ (mapcar '(lambda (r) (- (nth 3 r) (nth 1 r))) rects)) (float (length rects))))
      (setq avgW (/ (apply '+ (mapcar '(lambda (r) (- (nth 2 r) (nth 0 r))) rects)) (float (length rects))))
      (setq rowTol (* 0.45 avgH)
            colTol (* 0.45 avgW))
      (vl-sort rects
        (function
          (lambda (a b / ax ay bx by)
            (setq ax (* 0.5 (+ (nth 0 a) (nth 2 a)))
                  ay (* 0.5 (+ (nth 1 a) (nth 3 a)))
                  bx (* 0.5 (+ (nth 0 b) (nth 2 b)))
                  by (* 0.5 (+ (nth 1 b) (nth 3 b))))
            (if (= sortMode 0)
              ;; 先从上到下分行，同行从左到右
              (if (> (abs (- ay by)) rowTol)
                (> ay by)
                (< ax bx)
              )
              ;; 先从左到右分列，同列从上到下
              (if (> (abs (- ax bx)) colTol)
                (< ax bx)
                (> ay by)
              )
            )
          )
        )
      )
    )
  )
)

(defun cbt:scan-selection (ss / i ent ed etype rects lines r)
  (setq rects '() lines '() i 0)
  (while (< i (sslength ss))
    (setq ent (ssname ss i)
          ed (entget ent)
          etype (cdr (assoc 0 ed)))
    (cond
      ((= etype "LWPOLYLINE")
        (setq r (cbt:lwpoly-to-rect ent))
        (if r (setq rects (cons r rects)))
      )
      ((= etype "LINE")
        (setq lines (cons (list (cdr (assoc 10 ed)) (cdr (assoc 11 ed))) lines))
      )
      ((= etype "INSERT")
        (setq r (cbt:block-to-rect ent))
        (if r (setq rects (cons r rects)))
      )
    )
    (setq i (1+ i))
  )
  (if (>= (length lines) 4)
    (setq rects (append rects (cbt:find-four-line-rects lines)))
  )
  (cbt:filter-rects rects)
)

;;; ============================================================================
;;; 通用批量打印 (BPLOT)
;;; ============================================================================

(defun cbt:is-pdf-device (name / up)
  (setq up (strcase name))
  (or (vl-string-search "PDF" up) (vl-string-search "LA_PDF" up))
)

(defun cbt:get-active-layout (/ doc)
  (setq doc (vla-get-activedocument (vlax-get-acad-object)))
  (vla-get-activelayout doc)
)

(defun cbt:get-plot-devices (/ lay arr lst)
  (setq lay (cbt:get-active-layout))
  (vla-refreshplotdeviceinfo lay)
  (setq arr (vlax-variant-value (vla-getplotdevicenames lay)))
  (setq lst (vlax-safearray->list arr))
  (vl-remove-if
    '(lambda (d)
       (or (= (strcase d) "NONE") (= d "无") (= d ""))
     )
    lst
  )
)

(defun cbt:get-ctb-list (/ lay arr lst)
  (setq lay (cbt:get-active-layout))
  (setq arr (vlax-variant-value (vla-getplotstyletablenames lay)))
  (setq lst (vlax-safearray->list arr))
  (cons "无" (vl-remove-if '(lambda (s) (not (wcmatch (strcase s) "*.CTB"))) lst))
)

(defun cbt:get-paper-list (device / lay oldDev arr lst)
  (setq lay (cbt:get-active-layout))
  (setq oldDev (vla-get-configname lay))
  (vl-catch-all-apply 'vla-put-configname (list lay device))
  (vla-refreshplotdeviceinfo lay)
  (setq arr (vl-catch-all-apply '(lambda () (vlax-variant-value (vla-getcanonicalmedianames lay)))))
  (vl-catch-all-apply 'vla-put-configname (list lay oldDev))
  (if (vl-catch-all-error-p arr)
    '("ISO_A3_(420.00_x_297.00_MM)" "ISO_A4_(297.00_x_210.00_MM)")
    (progn
      (setq lst (vlax-safearray->list arr))
      ;; 常用 ISO A3/A4/A2/A1/A0 排在前面
      (vl-sort lst
        '(lambda (a b)
           (< (cbt:paper-rank a) (cbt:paper-rank b))
         )
      )
    )
  )
)

(defun cbt:paper-rank (name / up bonus)
  (setq up (strcase name))
  (setq bonus (if (vl-string-search "FULL_BLEED" up) 0 10))
  (cond
    ((vl-string-search "A3" up) (+ 0 bonus))
    ((vl-string-search "A4" up) (+ 1 bonus))
    ((vl-string-search "A2" up) (+ 2 bonus))
    ((vl-string-search "A1" up) (+ 3 bonus))
    ((vl-string-search "A0" up) (+ 4 bonus))
    (T 50)
  )
)

;;; 根据矩形短边尺寸和目标纸张名估算最匹配的标准比例 (1=N)
(defun cbt:calc-std-scale (rect paperName / w h shortSide paperShort scales best bestErr s err)
  (setq w (- (nth 2 rect) (nth 0 rect))
        h (- (nth 3 rect) (nth 1 rect))
        shortSide (min w h))
  (setq paperName (strcase paperName))
  (setq paperShort
    (cond
      ((vl-string-search "A0" paperName) 841.0)
      ((vl-string-search "A1" paperName) 594.0)
      ((vl-string-search "A2" paperName) 420.0)
      ((vl-string-search "A4" paperName) 210.0)
      (T 297.0) ; 默认 A3 短边
    )
  )
  (setq scales '(0.1 0.2 0.25 0.5 1.0 2.0 5.0 10.0 20.0 25.0 30.0 40.0 50.0 60.0 75.0 100.0 125.0 150.0 200.0 250.0 300.0 400.0 500.0 1000.0))
  (setq best 1.0 bestErr 1e99)
  (foreach s scales
    (setq err (abs (- (/ shortSide s) paperShort)))
    (if (< err bestErr)
      (setq bestErr err best s)
    )
  )
  (strcat "1=" (rtos best 2 4))
)

(defun cbt:fill-list (key items)
  (start_list key)
  (mapcar 'add_list items)
  (end_list)
)

(defun cbt:index-of (val lst / idx found)
  (setq idx 0 found -1)
  (foreach item lst
    (if (and (= found -1) (= (strcase item) (strcase val)))
      (setq found idx)
    )
    (setq idx (1+ idx))
  )
  (if (>= found 0) found 0)
)

(defun c:BPLOT (/ ss rects dclPath dclId allDevices curDevices curPapers ctbList
                  modeIdx sortIdx scaleModeIdx devIdx paperIdx ctbIdx
                  outdir prefix startVal dirIdx stepVal padVal suffix
                  ok oldCmdEcho oldBgPlot idx rect p1 p2 orient scaleArg ctbArg
                  label outFile successCount failCount curDev curPaper curCtb)
  (princ "\n请选择要批量打印的矩形图框（支持闭合多段线、四直线矩形、图块）: ")
  (setq ss (ssget '((0 . "LWPOLYLINE,LINE,INSERT"))))
  (if (not ss)
    (progn (princ "\n已取消选择。") (princ))
    (progn
      (setq rects (cbt:scan-selection ss))
      (if (not rects)
        (progn (princ "\n未在选中对象中识别到有效矩形图框。") (princ))
        (progn
          (setq allDevices (cbt:get-plot-devices))
          (setq ctbList (cbt:get-ctb-list))
          (if (= *cbt-plot-outdir* "")
            (setq *cbt-plot-outdir* (strcat (getvar "DWGPREFIX") "PDF"))
          )

          (setq modeIdx *cbt-plot-mode*
                sortIdx *cbt-plot-sort*
                scaleModeIdx *cbt-plot-scale-mode*
                outdir *cbt-plot-outdir*
                prefix *cbt-plot-prefix*
                startVal *cbt-plot-start*
                dirIdx *cbt-plot-desc*
                stepVal *cbt-plot-step*
                padVal *cbt-plot-pad*
                suffix *cbt-plot-suffix*)

          (defun cbt:refresh-devices (mIdx / filtered)
            (setq filtered
              (if (= mIdx 0)
                (vl-remove-if-not 'cbt:is-pdf-device allDevices)
                (vl-remove-if 'cbt:is-pdf-device allDevices)
              )
            )
            (if (not filtered) (setq filtered allDevices))
            (setq curDevices filtered)
            (cbt:fill-list "device" curDevices)
            (setq devIdx (cbt:index-of *cbt-plot-device* curDevices))
            (set_tile "device" (itoa devIdx))
            (cbt:refresh-papers (nth devIdx curDevices))
          )

          (defun cbt:refresh-papers (devName)
            (setq curPapers (cbt:get-paper-list devName))
            (cbt:fill-list "paper" curPapers)
            (setq paperIdx (cbt:index-of *cbt-plot-paper* curPapers))
            (set_tile "paper" (itoa paperIdx))
          )

          (defun cbt:update-plot-preview (/ p s d st pd sf)
            (setq p (get_tile "prefix")
                  s (atoi (get_tile "start"))
                  d (atoi (get_tile "dir"))
                  st (max 1 (atoi (get_tile "step")))
                  pd (max 0 (atoi (get_tile "pad")))
                  sf (get_tile "suffix"))
            (set_tile "preview"
              (strcat "文件名示例: " (cbt:preview-seq p sf s st d pd ".pdf")))
          )

          (setq dclPath (cbt:ensure-dcl))
          (setq dclId (load_dialog dclPath))
          (if (or (< dclId 0) (not (new_dialog "cbt_bplot_dlg" dclId)))
            (princ "\n无法加载批量打印对话框。")
            (progn
              (set_tile "info_frames" (strcat "已识别矩形图框: " (itoa (length rects)) " 个"))
              (cbt:fill-list "mode" '("输出 PDF 文件" "实体打印机直接打印"))
              (cbt:fill-list "sort" '("从左到右，从上到下" "从上到下，从左到右"))
              (cbt:fill-list "scale_mode" '("自动匹配标准比例" "布满图纸 (Fit)"))
              (cbt:fill-list "dir" '("递增 (+)" "递减 (-)"))
              (cbt:fill-list "ctb" ctbList)

              (set_tile "mode" (itoa modeIdx))
              (set_tile "sort" (itoa sortIdx))
              (set_tile "scale_mode" (itoa scaleModeIdx))
              (setq ctbIdx (cbt:index-of *cbt-plot-ctb* ctbList))
              (set_tile "ctb" (itoa ctbIdx))

              (cbt:refresh-devices modeIdx)

              (set_tile "outdir" outdir)
              (set_tile "prefix" prefix)
              (set_tile "start" (itoa startVal))
              (set_tile "dir" (itoa dirIdx))
              (set_tile "step" (itoa stepVal))
              (set_tile "pad" (itoa padVal))
              (set_tile "suffix" suffix)
              (cbt:update-plot-preview)

              (action_tile "mode" "(setq modeIdx (atoi $value)) (cbt:refresh-devices modeIdx)")
              (action_tile "device" "(setq devIdx (atoi $value)) (cbt:refresh-papers (nth devIdx curDevices))")
              (action_tile "prefix" "(cbt:update-plot-preview)")
              (action_tile "start"  "(cbt:update-plot-preview)")
              (action_tile "dir"    "(cbt:update-plot-preview)")
              (action_tile "step"   "(cbt:update-plot-preview)")
              (action_tile "pad"    "(cbt:update-plot-preview)")
              (action_tile "suffix" "(cbt:update-plot-preview)")

              (action_tile "accept"
                "(setq modeIdx (atoi (get_tile \"mode\"))
                       sortIdx (atoi (get_tile \"sort\"))
                       scaleModeIdx (atoi (get_tile \"scale_mode\"))
                       devIdx (atoi (get_tile \"device\"))
                       paperIdx (atoi (get_tile \"paper\"))
                       ctbIdx (atoi (get_tile \"ctb\"))
                       outdir (get_tile \"outdir\")
                       prefix (get_tile \"prefix\")
                       startVal (atoi (get_tile \"start\"))
                       dirIdx (atoi (get_tile \"dir\"))
                       stepVal (max 1 (atoi (get_tile \"step\")))
                       padVal (max 0 (atoi (get_tile \"pad\")))
                       suffix (get_tile \"suffix\"))
                 (done_dialog 1)"
              )
              (action_tile "cancel" "(done_dialog 0)")

              (setq ok (start_dialog))
              (unload_dialog dclId)

              (if (= ok 1)
                (progn
                  (setq curDev (nth devIdx curDevices)
                        curPaper (nth paperIdx curPapers)
                        curCtb (nth ctbIdx ctbList))
                  ;; 记忆本次参数
                  (setq *cbt-plot-mode* modeIdx
                        *cbt-plot-sort* sortIdx
                        *cbt-plot-scale-mode* scaleModeIdx
                        *cbt-plot-device* curDev
                        *cbt-plot-paper* curPaper
                        *cbt-plot-ctb* curCtb
                        *cbt-plot-outdir* outdir
                        *cbt-plot-prefix* prefix
                        *cbt-plot-start* startVal
                        *cbt-plot-desc* dirIdx
                        *cbt-plot-step* stepVal
                        *cbt-plot-pad* padVal
                        *cbt-plot-suffix* suffix)

                  (if (= modeIdx 0)
                    (vl-mkdir outdir)
                  )

                  (setq rects (cbt:sort-rects rects sortIdx))
                  (setq oldCmdEcho (getvar "CMDECHO")
                        oldBgPlot  (getvar "BACKGROUNDPLOT"))
                  (setvar "CMDECHO" 0)
                  (if oldBgPlot (setvar "BACKGROUNDPLOT" 0))

                  (setq idx 0 successCount 0 failCount 0)
                  (setq ctbArg (if (= curCtb "无") "." curCtb))

                  (foreach rect rects
                    (setq p1 (list (nth 0 rect) (nth 1 rect))
                          p2 (list (nth 2 rect) (nth 3 rect)))
                    (setq orient (if (>= (- (nth 2 rect) (nth 0 rect)) (- (nth 3 rect) (nth 1 rect))) "L" "P"))
                    (setq scaleArg (if (= scaleModeIdx 1) "Fit" (cbt:calc-std-scale rect curPaper)))
                    (setq label (cbt:format-num idx prefix suffix startVal stepVal dirIdx padVal))
                    (princ (strcat "\n正在打印 (" (itoa (1+ idx)) "/" (itoa (length rects)) "): " label " [" scaleArg "] ..."))

                    (if (= modeIdx 0)
                      ;; 输出 PDF 文件
                      (progn
                        (setq outFile (strcat (cbt:ensure-trailing-slash outdir)
                                              (cbt:sanitize-filename label) ".pdf"))
                        (if (findfile outFile) (vl-file-delete outFile))
                        (if (vl-catch-all-error-p
                              (vl-catch-all-apply
                                '(lambda ()
                                   (command "_.-PLOT"
                                            "Y"           ; 详细配置
                                            ""            ; 当前布局/模型
                                            curDev        ; 设备
                                            curPaper      ; 纸张
                                            "M"           ; 毫米
                                            orient        ; 横向/纵向
                                            "N"           ; 不上下颠倒
                                            "W"           ; 窗口
                                            p1 p2         ; 窗口两角点
                                            scaleArg      ; 比例或 Fit
                                            "C"           ; 居中打印
                                            "Y"           ; 使用打印样式
                                            ctbArg        ; CTB
                                            "Y"           ; 打印线宽
                                            "A"           ; 着色打印按显示(模型空间)
                                            outFile       ; 输出文件名
                                            "N"           ; 不保存页面设置修改
                                            "Y")          ; 继续打印
                                 )))
                          (setq failCount (1+ failCount))
                          (setq successCount (1+ successCount))
                        )
                      )
                      ;; 实体打印机直接打印
                      (if (vl-catch-all-error-p
                            (vl-catch-all-apply
                              '(lambda ()
                                 (command "_.-PLOT"
                                          "Y"
                                          ""
                                          curDev
                                          curPaper
                                          "M"
                                          orient
                                          "N"
                                          "W"
                                          p1 p2
                                          scaleArg
                                          "C"
                                          "Y"
                                          ctbArg
                                          "Y"
                                          "A"
                                          "N"           ; 不打印到文件
                                          "N"           ; 不保存页面设置修改
                                          "Y")          ; 继续打印
                               )))
                        (setq failCount (1+ failCount))
                        (setq successCount (1+ successCount))
                      )
                    )
                    (setq idx (1+ idx))
                  )

                  (if oldBgPlot (setvar "BACKGROUNDPLOT" oldBgPlot))
                  (setvar "CMDECHO" oldCmdEcho)
                  (princ (strcat "\n批量打印完成！成功 " (itoa successCount) " 张，失败 " (itoa failCount) " 张。"))
                )
              )
            )
          )
        )
      )
    )
  )
  (princ)
)

;;; ============================================================================
;;; 逐点批量编号 (BNUM)
;;; 支持：起始值、递增/递减、步长、补零、前缀/后缀、字高(含图中量取)、无框/圆圈/方框、撤销(U)
;;; ============================================================================

(defun cbt:bnum-dialog (/ dclPath dclId res done pickDist)
  (setq done nil)
  (while (not done)
    (setq dclPath (cbt:ensure-dcl))
    (setq dclId (load_dialog dclPath))
    (if (or (< dclId 0) (not (new_dialog "cbt_bnum_dlg" dclId)))
      (progn (princ "\n无法加载批量编号对话框。") (setq res 0 done T))
      (progn
        (cbt:fill-list "dir" '("递增 (+)" "递减 (-)"))
        (cbt:fill-list "frame" '("无外框" "圆圈外框" "矩形方框"))

        (set_tile "start"  (itoa *cbt-bnum-start*))
        (set_tile "dir"    (itoa *cbt-bnum-desc*))
        (set_tile "step"   (itoa *cbt-bnum-step*))
        (set_tile "pad"    (itoa *cbt-bnum-pad*))
        (set_tile "prefix" *cbt-bnum-prefix*)
        (set_tile "suffix" *cbt-bnum-suffix*)
        (set_tile "height" (rtos *cbt-bnum-height* 2 3))
        (set_tile "frame"  (itoa *cbt-bnum-frame*))

        (defun cbt:update-bnum-preview ()
          (set_tile "preview"
            (strcat "编号预览: "
              (cbt:preview-seq
                (get_tile "prefix")
                (get_tile "suffix")
                (atoi (get_tile "start"))
                (max 1 (atoi (get_tile "step")))
                (atoi (get_tile "dir"))
                (max 0 (atoi (get_tile "pad")))
                ""
              )
            )
          )
        )
        (cbt:update-bnum-preview)

        (action_tile "start"  "(cbt:update-bnum-preview)")
        (action_tile "dir"    "(cbt:update-bnum-preview)")
        (action_tile "step"   "(cbt:update-bnum-preview)")
        (action_tile "pad"    "(cbt:update-bnum-preview)")
        (action_tile "prefix" "(cbt:update-bnum-preview)")
        (action_tile "suffix" "(cbt:update-bnum-preview)")

        (defun cbt:capture-bnum-tiles (/ h)
          (setq *cbt-bnum-start*  (atoi (get_tile "start"))
                *cbt-bnum-desc*   (atoi (get_tile "dir"))
                *cbt-bnum-step*   (max 1 (atoi (get_tile "step")))
                *cbt-bnum-pad*    (max 0 (atoi (get_tile "pad")))
                *cbt-bnum-prefix* (get_tile "prefix")
                *cbt-bnum-suffix* (get_tile "suffix")
                *cbt-bnum-frame*  (atoi (get_tile "frame")))
          (setq h (atof (get_tile "height")))
          (if (> h 0.0) (setq *cbt-bnum-height* h))
        )

        (action_tile "pick_h" "(cbt:capture-bnum-tiles) (done_dialog 2)")
        (action_tile "accept" "(cbt:capture-bnum-tiles) (done_dialog 1)")
        (action_tile "cancel" "(done_dialog 0)")

        (setq res (start_dialog))
        (unload_dialog dclId)

        (if (= res 2)
          (progn
            (setq pickDist (getdist "\n在图中指定两点距离作为字高: "))
            (if (and pickDist (> pickDist 0.0))
              (setq *cbt-bnum-height* pickDist)
            )
          )
          (setq done T)
        )
      )
    )
  )
  (= res 1)
)

;;; 在指定点(UCS)创建居中编号文字及可选外框，返回创建的图元名列表
(defun cbt:create-number-at (ptUcs label h frameStyle / ptWcs ents txtEnt box w hBox pad r hw hh x y)
  (setq ptWcs (trans ptUcs 1 0))
  (setq ents '())
  (setq txtEnt
    (entmakex
      (list
        '(0 . "TEXT")
        (cons 10 ptWcs)
        (cons 11 ptWcs)
        (cons 40 h)
        (cons 1 label)
        '(72 . 1) ; 水平居中
        '(73 . 2) ; 垂直居中
      )
    )
  )
  (if txtEnt
    (progn
      (setq ents (cons txtEnt ents))
      (if (> frameStyle 0)
        (progn
          ;; 用 textbox 计算精确宽高，失败则按字符数估算
          (setq box (textbox (entget txtEnt)))
          (if box
            (setq w (- (car (cadr box)) (car (car box)))
                  hBox (- (cadr (cadr box)) (cadr (car box))))
            (setq w (* (max 1 (strlen label)) h 0.72)
                  hBox h)
          )
          (setq pad (* h 0.35))
          (cond
            ;; 圆圈外框
            ((= frameStyle 1)
              (setq r (max (* h 0.8) (+ (sqrt (+ (* 0.25 w w) (* 0.25 hBox hBox))) pad)))
              (setq ents
                (cons
                  (entmakex
                    (list '(0 . "CIRCLE") (cons 10 ptWcs) (cons 40 r))
                  )
                  ents
                )
              )
            )
            ;; 矩形方框
            ((= frameStyle 2)
              (setq hw (+ (* 0.5 w) pad)
                    hh (+ (* 0.5 hBox) pad)
                    x (car ptWcs)
                    y (cadr ptWcs))
              (setq ents
                (cons
                  (entmakex
                    (list
                      '(0 . "LWPOLYLINE")
                      '(100 . "AcDbEntity")
                      '(100 . "AcDbPolyline")
                      '(90 . 4)
                      '(70 . 1)
                      (list 10 (- x hw) (- y hh))
                      (list 10 (+ x hw) (- y hh))
                      (list 10 (+ x hw) (+ y hh))
                      (list 10 (- x hw) (+ y hh))
                    )
                  )
                  ents
                )
              )
            )
          )
        )
      )
    )
  )
  ents
)

(defun c:BNUM (/ idx undoStack loop label pt created lastEntry)
  (if (not (cbt:bnum-dialog))
    (princ "\n已取消批量编号。")
    (progn
      (setq idx 0 undoStack '() loop T)
      (while loop
        (setq label (cbt:format-num idx *cbt-bnum-prefix* *cbt-bnum-suffix*
                                    *cbt-bnum-start* *cbt-bnum-step*
                                    *cbt-bnum-desc* *cbt-bnum-pad*))
        (initget "U S")
        (setq pt (getpoint (strcat "\n指定编号 [" label "] 放置点 [撤销(U)/设置(S)] <结束>: ")))
        (cond
          ((null pt)
            (setq loop nil)
          )
          ((= pt "U")
            (if undoStack
              (progn
                (setq lastEntry (car undoStack)
                      undoStack (cdr undoStack))
                (foreach e (cdr lastEntry)
                  (if (and e (entget e)) (entdel e))
                )
                (setq idx (car lastEntry))
                (princ "\n已撤销上一个编号。")
              )
              (princ "\n没有可撤销的编号。")
            )
          )
          ((= pt "S")
            (setq *cbt-bnum-start*
              (if (= *cbt-bnum-desc* 1)
                (- *cbt-bnum-start* (* idx *cbt-bnum-step*))
                (+ *cbt-bnum-start* (* idx *cbt-bnum-step*))
              )
            )
            (if (cbt:bnum-dialog)
              (setq idx 0)
            )
          )
          ((listp pt)
            (setq created (cbt:create-number-at pt label *cbt-bnum-height* *cbt-bnum-frame*))
            (if created
              (progn
                (setq undoStack (cons (cons idx created) undoStack))
                (setq idx (1+ idx))
              )
            )
          )
        )
      )
      (princ (strcat "\n逐点批量编号完成，共放置 " (itoa (length undoStack)) " 个编号。"))
    )
  )
  (princ)
)

;;; ============================================================================
;;; 坐标引线标注 (BCOORD)
;;; 两点法连续标注：第 1 点选待测点，第 2 点定引线拐点，自动左右拉出经典工程双行横线
;;; 支持：CAD 原生 XY / 测量坐标 XY 互换、WCS/UCS、单位系数、小数位数、起点样式、撤销(U)
;;; ============================================================================

;;; 不受 DIMZIN 影响的固定小数位格式化，并消除 -0.000
(defun cbt:format-fixed (val dec / oldDimzin eps s)
  (setq dec (max 0 (min 6 dec)))
  (setq eps (expt 10.0 (- (+ dec 1))))
  (if (< (abs val) eps) (setq val 0.0))
  (setq oldDimzin (getvar "DIMZIN"))
  (setvar "DIMZIN" 0)
  (setq s (rtos val 2 dec))
  (setvar "DIMZIN" oldDimzin)
  s
)

(defun cbt:format-coord-pair (rawX rawY axisMode unitScale dec xPre yPre / dx dy)
  (if (<= unitScale 0.0) (setq unitScale 1.0))
  (if (= axisMode 1)
    (setq dx (* rawY unitScale) dy (* rawX unitScale))
    (setq dx (* rawX unitScale) dy (* rawY unitScale))
  )
  (list
    (strcat xPre (cbt:format-fixed dx dec))
    (strcat yPre (cbt:format-fixed dy dec))
  )
)

(defun cbt:bcoord-dialog (/ dclPath dclId res done pickDist)
  (setq done nil)
  (while (not done)
    (setq dclPath (cbt:ensure-dcl))
    (setq dclId (load_dialog dclPath))
    (if (or (< dclId 0) (not (new_dialog "cbt_bcoord_dlg" dclId)))
      (progn (princ "\n无法加载坐标标注对话框。") (setq res 0 done T))
      (progn
        (cbt:fill-list "axis_mode"
          '("CAD 原生坐标 (X=图纸X, Y=图纸Y)" "测量坐标 XY 互换 (X=图纸Y, Y=图纸X)"))
        (cbt:fill-list "coord_src" '("世界坐标 (WCS)" "当前坐标 (UCS)"))
        (cbt:fill-list "decimals" '("0 位" "1 位" "2 位" "3 位" "4 位" "5 位" "6 位"))
        (cbt:fill-list "start_style" '("实心箭头" "实心圆点" "无起点符号"))

        (set_tile "axis_mode"   (itoa *cbt-coord-axis*))
        (set_tile "coord_src"   (itoa *cbt-coord-src*))
        (set_tile "decimals"    (itoa *cbt-coord-dec*))
        (set_tile "unit_scale"  (rtos *cbt-coord-scale* 2 6))
        (set_tile "xprefix"     *cbt-coord-xpre*)
        (set_tile "yprefix"     *cbt-coord-ypre*)
        (set_tile "height"      (rtos *cbt-coord-height* 2 3))
        (set_tile "start_style" (itoa *cbt-coord-start*))

        (defun cbt:update-coord-preview (/ sc pair)
          (setq sc (atof (get_tile "unit_scale")))
          (if (<= sc 0.0) (setq sc 1.0))
          (setq pair
            (cbt:format-coord-pair
              500123.456 3123456.789
              (atoi (get_tile "axis_mode"))
              sc
              (atoi (get_tile "decimals"))
              (get_tile "xprefix")
              (get_tile "yprefix")
            )
          )
          (set_tile "preview" (strcat "预览: " (car pair) "  /  " (cadr pair)))
        )
        (cbt:update-coord-preview)

        (action_tile "axis_mode"  "(cbt:update-coord-preview)")
        (action_tile "decimals"   "(cbt:update-coord-preview)")
        (action_tile "unit_scale" "(cbt:update-coord-preview)")
        (action_tile "xprefix"    "(cbt:update-coord-preview)")
        (action_tile "yprefix"    "(cbt:update-coord-preview)")

        (defun cbt:capture-coord-tiles (/ sc h)
          (setq *cbt-coord-axis*  (atoi (get_tile "axis_mode"))
                *cbt-coord-src*   (atoi (get_tile "coord_src"))
                *cbt-coord-dec*   (atoi (get_tile "decimals"))
                *cbt-coord-xpre*  (get_tile "xprefix")
                *cbt-coord-ypre*  (get_tile "yprefix")
                *cbt-coord-start* (atoi (get_tile "start_style")))
          (setq sc (atof (get_tile "unit_scale")))
          (if (> sc 0.0) (setq *cbt-coord-scale* sc))
          (setq h (atof (get_tile "height")))
          (if (> h 0.0) (setq *cbt-coord-height* h))
        )

        (action_tile "pick_h" "(cbt:capture-coord-tiles) (done_dialog 2)")
        (action_tile "accept" "(cbt:capture-coord-tiles) (done_dialog 1)")
        (action_tile "cancel" "(done_dialog 0)")

        (setq res (start_dialog))
        (unload_dialog dclId)

        (if (= res 2)
          (progn
            (setq pickDist (getdist "\n在图中指定两点距离作为字高: "))
            (if (and pickDist (> pickDist 0.0))
              (setq *cbt-coord-height* pickDist)
            )
          )
          (setq done T)
        )
      )
    )
  )
  (= res 1)
)

;;; 绘制经典双行引线坐标标注，返回新建图元名列表
(defun cbt:create-coord-leader (p1Ucs p2Ucs / p1Wcs rawX rawY pair topLine botLine
                                h rot goRight dir topW botW maxW marginX gapY landingLen
                                p3Ucs p2Wcs p3Wcs textStartX topPosW botPosW
                                ents txtTop txtBot boxTop boxBot segLen aLen aWid ux uy tip tail r d)
  (setq p1Wcs (trans p1Ucs 1 0))
  (if (= *cbt-coord-src* 1)
    (setq rawX (car p1Ucs) rawY (cadr p1Ucs))
    (setq rawX (car p1Wcs) rawY (cadr p1Wcs))
  )
  (setq pair (cbt:format-coord-pair rawX rawY *cbt-coord-axis* *cbt-coord-scale*
                                    *cbt-coord-dec* *cbt-coord-xpre* *cbt-coord-ypre*))
  (setq topLine (car pair) botLine (cadr pair))
  (setq h *cbt-coord-height*)
  (setq rot (angle '(0.0 0.0 0.0) (trans '(1.0 0.0 0.0) 1 0 T)))
  (setq goRight (>= (car p2Ucs) (- (car p1Ucs) 1e-6)))
  (setq dir (if goRight 1.0 -1.0))
  (setq ents '())

  ;; 先按字符长度估算宽度，待创建文字后再用 textbox 校准
  (setq topW (* (max 2 (strlen topLine)) h 0.68)
        botW (* (max 2 (strlen botLine)) h 0.68))
  (setq boxTop (textbox (list '(0 . "TEXT") (cons 40 h) (cons 1 topLine))))
  (if boxTop (setq topW (- (car (cadr boxTop)) (car (car boxTop)))))
  (setq boxBot (textbox (list '(0 . "TEXT") (cons 40 h) (cons 1 botLine))))
  (if boxBot (setq botW (- (car (cadr boxBot)) (car (car boxBot)))))

  (setq maxW (max topW botW)
        marginX (* h 0.25)
        gapY (* h 0.25)
        landingLen (max (+ maxW (* marginX 2.2)) (* h 3.0)))

  (setq p3Ucs (list (+ (car p2Ucs) (* dir landingLen)) (cadr p2Ucs) (caddr p2Ucs)))
  (setq p2Wcs (trans p2Ucs 1 0)
        p3Wcs (trans p3Ucs 1 0))

  ;; 1. 引线主折线 (P1 -> P2 -> P3)
  (setq ents
    (cons
      (entmakex
        (list
          '(0 . "LWPOLYLINE")
          '(100 . "AcDbEntity")
          '(100 . "AcDbPolyline")
          '(90 . 3)
          '(70 . 0)
          (list 10 (car p1Wcs) (cadr p1Wcs))
          (list 10 (car p2Wcs) (cadr p2Wcs))
          (list 10 (car p3Wcs) (cadr p3Wcs))
        )
      )
      ents
    )
  )

  ;; 2. 起点符号 (0=实心箭头, 1=实心圆点, 2=无)
  (cond
    ((= *cbt-coord-start* 0)
      (setq segLen (distance (list (car p1Wcs) (cadr p1Wcs)) (list (car p2Wcs) (cadr p2Wcs))))
      (if (> segLen 1e-6)
        (progn
          (setq aLen (min (* h 0.95) (* segLen 0.5))
                aWid (* aLen 0.34)
                ux (/ (- (car p2Wcs) (car p1Wcs)) segLen)
                uy (/ (- (cadr p2Wcs) (cadr p1Wcs)) segLen)
                tip (list (car p1Wcs) (cadr p1Wcs))
                tail (list (+ (car p1Wcs) (* ux aLen)) (+ (cadr p1Wcs) (* uy aLen))))
          (setq ents
            (cons
              (entmakex
                (list
                  '(0 . "LWPOLYLINE")
                  '(100 . "AcDbEntity")
                  '(100 . "AcDbPolyline")
                  '(90 . 2)
                  '(70 . 0)
                  (cons 10 tip)
                  '(40 . 0.0)
                  (cons 41 aWid)
                  (cons 10 tail)
                  '(40 . 0.0)
                  '(41 . 0.0)
                )
              )
              ents
            )
          )
        )
      )
    )
    ((= *cbt-coord-start* 1)
      (setq d (* h 0.36) r (* d 0.25))
      (setq ents
        (cons
          (entmakex
            (list
              '(0 . "LWPOLYLINE")
              '(100 . "AcDbEntity")
              '(100 . "AcDbPolyline")
              '(90 . 2)
              '(70 . 1)
              (list 10 (- (car p1Wcs) r) (cadr p1Wcs))
              (cons 40 (* d 0.5))
              (cons 41 (* d 0.5))
              '(42 . 1.0)
              (list 10 (+ (car p1Wcs) r) (cadr p1Wcs))
              (cons 40 (* d 0.5))
              (cons 41 (* d 0.5))
              '(42 . 1.0)
            )
          )
          ents
        )
      )
    )
  )

  ;; 3. 上行与下行文字（左对齐于横线区间内）
  (setq textStartX (if goRight (+ (car p2Ucs) marginX) (+ (car p3Ucs) marginX)))
  (setq topPosW (trans (list textStartX (+ (cadr p2Ucs) gapY) (caddr p2Ucs)) 1 0)
        botPosW (trans (list textStartX (- (cadr p2Ucs) gapY h) (caddr p2Ucs)) 1 0))

  (setq txtTop
    (entmakex
      (list
        '(0 . "TEXT")
        (cons 10 topPosW)
        (cons 40 h)
        (cons 1 topLine)
        (cons 50 rot)
      )
    )
  )
  (setq txtBot
    (entmakex
      (list
        '(0 . "TEXT")
        (cons 10 botPosW)
        (cons 40 h)
        (cons 1 botLine)
        (cons 50 rot)
      )
    )
  )
  (if txtTop (setq ents (cons txtTop ents)))
  (if txtBot (setq ents (cons txtBot ents)))
  ents
)

(defun c:BCOORD (/ undoStack loop modeTag p1 p2 created lastGroup e)
  (if (not (cbt:bcoord-dialog))
    (princ "\n已取消坐标标注。")
    (progn
      (setq undoStack '() loop T)
      (while loop
        (setq modeTag (if (= *cbt-coord-axis* 1) "测量XY互换" "CAD原生XY"))
        (initget "U S")
        (setq p1 (getpoint (strcat "\n指定待标注坐标点 (" modeTag ") [撤销(U)/设置(S)] <结束>: ")))
        (cond
          ((null p1)
            (setq loop nil)
          )
          ((= p1 "U")
            (if undoStack
              (progn
                (setq lastGroup (car undoStack)
                      undoStack (cdr undoStack))
                (foreach e lastGroup
                  (if (and e (entget e)) (entdel e))
                )
                (princ (strcat "\n已撤销上一个坐标标注（剩余 " (itoa (length undoStack)) " 处）。"))
              )
              (princ "\n没有可撤销的坐标标注。")
            )
          )
          ((= p1 "S")
            (cbt:bcoord-dialog)
          )
          ((listp p1)
            (setq p2 (getpoint p1 "\n指定引线拐点位置: "))
            (if (listp p2)
              (progn
                (setq created (cbt:create-coord-leader p1 p2))
                (if created
                  (setq undoStack (cons created undoStack))
                )
              )
            )
          )
        )
      )
      (princ (strcat "\n坐标引线标注完成，共标注 " (itoa (length undoStack)) " 处。"))
    )
  )
  (princ)
)

;;; ============================================================================
;;; 长度与闭合面积统计 (BSTAT)
;;; 框选曲线与闭合图形（直线/多段线/圆弧/圆/椭圆/样条/面域/填充），
;;; 汇总总长度、闭合总面积与按图层分类明细，支持单位换算、小数位调整与写入图纸
;;; ============================================================================

(defun cbt:stat-factors (unitIdx)
  (cond
    ((= unitIdx 1) (list 0.001 1e-6 " m" " m^2"))
    ((= unitIdx 2) (list 0.01  1e-4 " m" " m^2"))
    (T             (list 1.0   1.0  ""   ""))
  )
)

(defun cbt:is-closed-curve (ent etype obj / pStart pEnd)
  (cond
    ((= etype "CIRCLE") T)
    ((or (= etype "ELLIPSE") (= etype "SPLINE") (= etype "LWPOLYLINE") (= etype "POLYLINE"))
      (if (vlax-curve-isclosed ent)
        T
        (progn
          (setq pStart (vl-catch-all-apply 'vlax-curve-getstartpoint (list ent))
                pEnd   (vl-catch-all-apply 'vlax-curve-getendpoint   (list ent)))
          (and (listp pStart) (listp pEnd) (< (distance pStart pEnd) 1e-4))
        )
      )
    )
    (T nil)
  )
)

;;; ============================================================================
;;; 多线段/曲线围合闭合图形面积引擎 (AutoLISP 2D 平面半边面遍历)
;;; 自动识别由多条开放直线、圆弧、开放多段线、样条曲线围合而成的闭合区域面积
;;; ============================================================================

(defun cbt:pt2d (p) (list (float (car p)) (float (cadr p))))

(defun cbt:dist2d (a b)
  (distance (list (car a) (cadr a)) (list (car b) (cadr b)))
)

(defun cbt:shoelace-chain (pts / acc p1 p2)
  (setq acc 0.0)
  (while (cdr pts)
    (setq p1 (car pts) p2 (cadr pts))
    (setq acc (+ acc (* 0.5 (- (* (car p1) (cadr p2)) (* (car p2) (cadr p1))))))
    (setq pts (cdr pts))
  )
  acc
)

(defun cbt:sample-curve-range (ent pStart pEnd steps / pts i par pt)
  (setq pts '() i 0)
  (while (<= i steps)
    (setq par (+ pStart (* (- pEnd pStart) (/ (float i) (float steps)))))
    (setq pt (vl-catch-all-apply 'vlax-curve-getpointatparam (list ent par)))
    (if (listp pt) (setq pts (cons (cbt:pt2d pt) pts)))
    (setq i (1+ i))
  )
  (reverse pts)
)

;;; 将单条开放曲线拆解为 (list kind lay pts len) 列表；kind=0 直线段，kind=1 曲线折线链
(defun cbt:curve-to-prim-edges (ent etype lay / p1 p2 len endP startP segCnt i a b m midChord d0 d1 slen pts out)
  (setq out '())
  (cond
    ((= etype "LINE")
      (setq p1 (vl-catch-all-apply 'vlax-curve-getstartpoint (list ent))
            p2 (vl-catch-all-apply 'vlax-curve-getendpoint   (list ent)))
      (if (and (listp p1) (listp p2))
        (progn
          (setq p1 (cbt:pt2d p1) p2 (cbt:pt2d p2) len (cbt:dist2d p1 p2))
          (if (> len 1e-6)
            (setq out (list (list 0 lay (list p1 p2) len)))
          )
        )
      )
    )
    ((= etype "LWPOLYLINE")
      (setq endP (vl-catch-all-apply 'vlax-curve-getendparam (list ent)))
      (if (and (numberp endP) (>= endP 1.0))
        (progn
          (setq segCnt (fix (+ endP 1e-6)) i 0)
          (while (< i segCnt)
            (setq a (vl-catch-all-apply 'vlax-curve-getpointatparam (list ent (float i)))
                  b (vl-catch-all-apply 'vlax-curve-getpointatparam (list ent (float (1+ i))))
                  m (vl-catch-all-apply 'vlax-curve-getpointatparam (list ent (+ i 0.5))))
            (if (and (listp a) (listp b))
              (progn
                (setq a (cbt:pt2d a) b (cbt:pt2d b))
                (setq d0 (vl-catch-all-apply 'vlax-curve-getdistatparam (list ent (float i)))
                      d1 (vl-catch-all-apply 'vlax-curve-getdistatparam (list ent (float (1+ i)))))
                (setq slen (if (and (numberp d0) (numberp d1)) (abs (- d1 d0)) (cbt:dist2d a b)))
                (if (> slen 1e-6)
                  (progn
                    (setq midChord (list (* 0.5 (+ (car a) (car b))) (* 0.5 (+ (cadr a) (cadr b)))))
                    (if (or (not (listp m)) (< (cbt:dist2d (cbt:pt2d m) midChord) 1e-4))
                      (setq out (cons (list 0 lay (list a b) slen) out))
                      (progn
                        (setq pts (cbt:sample-curve-range ent (float i) (float (1+ i)) 24))
                        (if (>= (length pts) 2)
                          (setq out (cons (list 1 lay pts slen) out))
                        )
                      )
                    )
                  )
                )
              )
            )
            (setq i (1+ i))
          )
        )
      )
    )
    (T
      (setq startP (vl-catch-all-apply 'vlax-curve-getstartparam (list ent))
            endP   (vl-catch-all-apply 'vlax-curve-getendparam   (list ent)))
      (if (and (numberp startP) (numberp endP) (> (abs (- endP startP)) 1e-9))
        (progn
          (setq len (vl-catch-all-apply 'vlax-curve-getdistatparam (list ent endP)))
          (if (and (numberp len) (> len 1e-6))
            (progn
              (setq pts (cbt:sample-curve-range ent startP endP 36))
              (if (>= (length pts) 2)
                (setq out (list (list 1 lay pts len)))
              )
            )
          )
        )
      )
    )
  )
  (reverse out)
)

;;; 点投影到直线段内部检测，成功返回参数 t in (eps, 1-eps)
(defun cbt:proj-pt-inside-seg (pt a b tol / dx dy lenSq len proj eps cx cy)
  (setq dx (- (car b) (car a))
        dy (- (cadr b) (cadr a))
        lenSq (+ (* dx dx) (* dy dy)))
  (if (< lenSq 1e-12)
    nil
    (progn
      (setq len (sqrt lenSq)
            proj (/ (+ (* (- (car pt) (car a)) dx) (* (- (cadr pt) (cadr a)) dy)) lenSq)
            eps (max 1e-6 (/ tol (max len 1e-6))))
      (if (and (> proj eps) (< proj (- 1.0 eps)))
        (progn
          (setq cx (+ (car a) (* dx proj))
                cy (+ (cadr a) (* dy proj)))
          (if (<= (cbt:dist2d pt (list cx cy)) tol) proj nil)
        )
        nil
      )
    )
  )
)

;;; 切分直线段的 T 型接点与严格 X 型交点
(defun cbt:split-straight-edges (straights curves tol / n i j si sj a1 a2 b1 b2 splits
                                 dax day dbx dby denom qpx qpy tA tB epsA epsB
                                 ts prevT out ax ay bx by curPt segLen c pS pE)
  (setq n (length straights))
  (if (= n 0)
    '()
    (progn
      (setq splits '() i 0)
      (while (< i n)
        (setq splits (cons (cons i '()) splits) i (1+ i))
      )
      ;; 1. 曲线端点落在直线内部
      (foreach c curves
        (setq pS (car (nth 2 c)) pE (last (nth 2 c)) i 0)
        (while (< i n)
          (setq si (nth i straights) a1 (car (nth 2 si)) a2 (cadr (nth 2 si)))
          (if (setq tA (cbt:proj-pt-inside-seg pS a1 a2 tol))
            (setq splits (subst (cons i (cons tA (cdr (assoc i splits)))) (assoc i splits) splits))
          )
          (if (setq tA (cbt:proj-pt-inside-seg pE a1 a2 tol))
            (setq splits (subst (cons i (cons tA (cdr (assoc i splits)))) (assoc i splits) splits))
          )
          (setq i (1+ i))
        )
      )
      ;; 2. 直线对直线 T 型接点与 X 交点（规模 <= 600 时启用全对检测）
      (if (<= n 600)
        (progn
          (setq i 0)
          (while (< i n)
            (setq si (nth i straights) a1 (car (nth 2 si)) a2 (cadr (nth 2 si)))
            (setq j (1+ i))
            (while (< j n)
              (setq sj (nth j straights) b1 (car (nth 2 sj)) b2 (cadr (nth 2 sj)))
              ;; 包围盒快筛
              (if (and (<= (min (car a1) (car a2)) (+ (max (car b1) (car b2)) tol))
                       (>= (+ (max (car a1) (car a2)) tol) (min (car b1) (car b2)))
                       (<= (min (cadr a1) (cadr a2)) (+ (max (cadr b1) (cadr b2)) tol))
                       (>= (+ (max (cadr a1) (cadr a2)) tol) (min (cadr b1) (cadr b2))))
                (progn
                  (if (setq tA (cbt:proj-pt-inside-seg b1 a1 a2 tol))
                    (setq splits (subst (cons i (cons tA (cdr (assoc i splits)))) (assoc i splits) splits)))
                  (if (setq tA (cbt:proj-pt-inside-seg b2 a1 a2 tol))
                    (setq splits (subst (cons i (cons tA (cdr (assoc i splits)))) (assoc i splits) splits)))
                  (if (setq tB (cbt:proj-pt-inside-seg a1 b1 b2 tol))
                    (setq splits (subst (cons j (cons tB (cdr (assoc j splits)))) (assoc j splits) splits)))
                  (if (setq tB (cbt:proj-pt-inside-seg a2 b1 b2 tol))
                    (setq splits (subst (cons j (cons tB (cdr (assoc j splits)))) (assoc j splits) splits)))

                  (setq dax (- (car a2) (car a1)) day (- (cadr a2) (cadr a1))
                        dbx (- (car b2) (car b1)) dby (- (cadr b2) (cadr b1))
                        denom (- (* dax dby) (* day dbx)))
                  (if (> (abs denom) (* 1e-10 (nth 3 si) (nth 3 sj)))
                    (progn
                      (setq qpx (- (car b1) (car a1)) qpy (- (cadr b1) (cadr a1))
                            tA (/ (- (* qpx dby) (* qpy dbx)) denom)
                            tB (/ (- (* qpx day) (* qpy dax)) denom)
                            epsA (max 1e-6 (/ tol (max (nth 3 si) 1e-6)))
                            epsB (max 1e-6 (/ tol (max (nth 3 sj) 1e-6))))
                      (if (and (>= tA (- epsA)) (<= tA (+ 1.0 epsA))
                               (>= tB (- epsB)) (<= tB (+ 1.0 epsB)))
                        (progn
                          (if (and (> tA epsA) (< tA (- 1.0 epsA)))
                            (setq splits (subst (cons i (cons tA (cdr (assoc i splits)))) (assoc i splits) splits)))
                          (if (and (> tB epsB) (< tB (- 1.0 epsB)))
                            (setq splits (subst (cons j (cons tB (cdr (assoc j splits)))) (assoc j splits) splits)))
                        )
                      )
                    )
                  )
                )
              )
              (setq j (1+ j))
            )
            (setq i (1+ i))
          )
        )
      )
      ;; 3. 按参数切分直线
      (setq out '() i 0)
      (while (< i n)
        (setq si (nth i straights)
              a1 (car (nth 2 si)) a2 (cadr (nth 2 si))
              ts (cdr (assoc i splits)))
        (if (not ts)
          (setq out (cons si out))
          (progn
            (setq ts (vl-sort ts '<)
                  prevT 0.0
                  epsA (max 1e-6 (/ tol (max (nth 3 si) 1e-6))))
            (foreach tA ts
              (if (and (> tA (+ prevT epsA)) (< tA (- 1.0 epsA)))
                (progn
                  (setq ax (+ (car a1) (* (- (car a2) (car a1)) prevT))
                        ay (+ (cadr a1) (* (- (cadr a2) (cadr a1)) prevT))
                        bx (+ (car a1) (* (- (car a2) (car a1)) tA))
                        by (+ (cadr a1) (* (- (cadr a2) (cadr a1)) tA))
                        segLen (cbt:dist2d (list ax ay) (list bx by)))
                  (if (> segLen 1e-6)
                    (setq out (cons (list 0 (nth 1 si) (list (list ax ay) (list bx by)) segLen) out))
                  )
                  (setq prevT tA)
                )
              )
            )
            (setq ax (+ (car a1) (* (- (car a2) (car a1)) prevT))
                  ay (+ (cadr a1) (* (- (cadr a2) (cadr a1)) prevT))
                  segLen (cbt:dist2d (list ax ay) a2))
            (if (> segLen 1e-6)
              (setq out (cons (list 0 (nth 1 si) (list (list ax ay) a2) segLen) out))
            )
          )
        )
        (setq i (1+ i))
      )
      (reverse out)
    )
  )
)

;;; 返回多线段围合闭合区域列表，每项为 (list dominantLayer area)
(defun cbt:extract-composite-areas (openCurves / tol straights curves item prims p
                                    verts nextVid vFindOrAdd edges nextEid
                                    dedupKeys u v key pts midPt aU aV
                                    degMap changed keepEdges e activeMap
                                    outMap heList he twinList visited
                                    startHe cur cycle closed step maxStep
                                    eData dir targetV oList tIdx nIdx nextHe
                                    sArea ePts visitCnt cntItem layLens bCnt bestLay bestLen
                                    results)
  (setq tol 1e-3 results '())
  (if (< (length openCurves) 2)
    results
    (progn
      ;; 1. 拆解原始几何边
      (setq straights '() curves '())
      (foreach item openCurves
        (setq prims (cbt:curve-to-prim-edges (nth 0 item) (nth 1 item) (nth 2 item)))
        (foreach p prims
          (if (= (nth 0 p) 0)
            (setq straights (cons p straights))
            (setq curves (cons p curves))
          )
        )
      )
      (setq straights (cbt:split-straight-edges (reverse straights) (reverse curves) tol))
      (setq prims (append straights (reverse curves)))
      (if (< (length prims) 2)
        results
        (progn
          ;; 2. 端点容差吸附构造顶点表 + 边去重
          (setq verts '() nextVid 0 edges '() nextEid 0 dedupKeys '())
          (defun vFindOrAdd (pt / found bestD bestId vItem d)
            (setq bestId nil bestD (+ tol 1e-9))
            (foreach vItem verts
              (setq d (cbt:dist2d pt (cdr vItem)))
              (if (<= d bestD)
                (setq bestD d bestId (car vItem))
              )
            )
            (if bestId
              bestId
              (progn
                (setq bestId nextVid nextVid (1+ nextVid)
                      verts (cons (cons bestId pt) verts))
                bestId
              )
            )
          )
          (foreach p prims
            (setq pts (nth 2 p)
                  u (vFindOrAdd (car pts))
                  v (vFindOrAdd (last pts)))
            (if (/= u v)
              (progn
                (if (= (nth 0 p) 0)
                  (setq key (list 0 (min u v) (max u v)))
                  (progn
                    (setq midPt (nth (/ (length pts) 2) pts))
                    (setq key (list 1 (min u v) (max u v)
                                    (fix (+ (/ (car midPt) tol) 0.5))
                                    (fix (+ (/ (cadr midPt) tol) 0.5))))
                  )
                )
                (if (not (member key dedupKeys))
                  (progn
                    (setq dedupKeys (cons key dedupKeys))
                    ;; 吸附后的精确起终点替换首尾，消除微小缝隙
                    (setq pts (append (list (cdr (assoc u verts)))
                                      (cdr (reverse (cdr (reverse pts))))
                                      (list (cdr (assoc v verts)))))
                    (setq aU (angle (nth 0 pts) (nth 1 pts))
                          aV (angle (last pts) (nth (- (length pts) 2) pts)))
                    ;; 边结构: (list eid u v lay pts len aU aV)
                    (setq edges (cons (list nextEid u v (nth 1 p) pts (nth 3 p) aU aV) edges)
                          nextEid (1+ nextEid))
                  )
                )
              )
            )
          )

          ;; 3. 迭代剪枝度 <= 1 的悬空边（2-core）
          (setq changed T)
          (while changed
            (setq changed nil degMap '())
            (foreach e edges
              (setq u (nth 1 e) v (nth 2 e))
              (setq degMap
                (if (assoc u degMap)
                  (subst (cons u (1+ (cdr (assoc u degMap)))) (assoc u degMap) degMap)
                  (cons (cons u 1) degMap)))
              (setq degMap
                (if (assoc v degMap)
                  (subst (cons v (1+ (cdr (assoc v degMap)))) (assoc v degMap) degMap)
                  (cons (cons v 1) degMap)))
            )
            (setq keepEdges '())
            (foreach e edges
              (if (and (>= (cdr (assoc (nth 1 e) degMap)) 2)
                       (>= (cdr (assoc (nth 2 e) degMap)) 2))
                (setq keepEdges (cons e keepEdges))
                (setq changed T)
              )
            )
            (setq edges keepEdges)
          )

          (if (< (length edges) 2)
            results
            (progn
              ;; 4. 构造半边表与每顶点逆时针排序出边列表
              ;; 半边编码: he = eid * 2 + dir (dir=0: u->v, dir=1: v->u), twin = (boole 6 he 1)
              (setq activeMap '() outMap '())
              (foreach e edges
                (setq activeMap (cons (cons (nth 0 e) e) activeMap))
                (setq u (nth 1 e) v (nth 2 e)
                      he (* (nth 0 e) 2))
                (setq outMap
                  (if (assoc u outMap)
                    (subst (cons u (cons (cons he (nth 6 e)) (cdr (assoc u outMap)))) (assoc u outMap) outMap)
                    (cons (cons u (list (cons he (nth 6 e)))) outMap)))
                (setq outMap
                  (if (assoc v outMap)
                    (subst (cons v (cons (cons (1+ he) (nth 7 e)) (cdr (assoc v outMap)))) (assoc v outMap) outMap)
                    (cons (cons v (list (cons (1+ he) (nth 7 e)))) outMap)))
              )
              ;; 按出边角逆时针升序排序
              (setq outMap
                (mapcar
                  '(lambda (entry)
                     (cons (car entry)
                           (mapcar 'car (vl-sort (cdr entry) '(lambda (x y) (< (cdr x) (cdr y))))))
                   )
                  outMap
                )
              )

              ;; 5. 遍历所有半边，提取极小有界闭合面
              (setq visited '() maxStep (+ (* (length edges) 2) 4))
              (foreach e edges
                (foreach dir '(0 1)
                  (setq startHe (+ (* (nth 0 e) 2) dir))
                  (if (not (member startHe visited))
                    (progn
                      (setq cur startHe cycle '() closed nil step 0)
                      (while (and (< step maxStep) (not closed))
                        (if (member cur visited)
                          (setq closed (= cur startHe) step maxStep)
                          (progn
                            (setq visited (cons cur visited)
                                  cycle   (cons cur cycle)
                                  eData   (cdr (assoc (/ cur 2) activeMap))
                                  targetV (if (= (rem cur 2) 0) (nth 2 eData) (nth 1 eData))
                                  oList   (cdr (assoc targetV outMap))
                                  tIdx    (vl-position (if (= (rem cur 2) 0) (1+ cur) (1- cur)) oList))
                            (if (and oList tIdx)
                              (progn
                                (setq nIdx (rem (+ (1- tIdx) (length oList)) (length oList))
                                      nextHe (nth nIdx oList))
                                (if (= nextHe startHe)
                                  (setq closed T)
                                  (setq cur nextHe)
                                )
                              )
                              (setq step maxStep)
                            )
                          )
                        )
                        (setq step (1+ step))
                      )
                      (if (and closed (>= (length cycle) 2))
                        (progn
                          (setq cycle (reverse cycle) sArea 0.0 visitCnt '())
                          (foreach he cycle
                            (setq eData (cdr (assoc (/ he 2) activeMap))
                                  ePts  (if (= (rem he 2) 0) (nth 4 eData) (reverse (nth 4 eData))))
                            (setq sArea (+ sArea (cbt:shoelace-chain ePts)))
                            (setq visitCnt
                              (if (assoc (/ he 2) visitCnt)
                                (subst (cons (/ he 2) (1+ (cdr (assoc (/ he 2) visitCnt)))) (assoc (/ he 2) visitCnt) visitCnt)
                                (cons (cons (/ he 2) 1) visitCnt)))
                          )
                          (if (> sArea 1e-6)
                            (progn
                              (setq layLens '() bCnt 0)
                              (foreach cntItem visitCnt
                                (if (= (cdr cntItem) 1)
                                  (progn
                                    (setq bCnt (1+ bCnt)
                                          eData (cdr (assoc (car cntItem) activeMap)))
                                    (setq layLens
                                      (if (assoc (nth 3 eData) layLens)
                                        (subst (cons (nth 3 eData) (+ (cdr (assoc (nth 3 eData) layLens)) (nth 5 eData)))
                                               (assoc (nth 3 eData) layLens) layLens)
                                        (cons (cons (nth 3 eData) (nth 5 eData)) layLens)))
                                  )
                                )
                              )
                              (if (>= bCnt 2)
                                (progn
                                  (setq bestLay "0" bestLen -1.0)
                                  (foreach item layLens
                                    (if (> (cdr item) bestLen)
                                      (setq bestLen (cdr item) bestLay (car item))
                                    )
                                  )
                                  (setq results (cons (list bestLay sArea) results))
                                )
                              )
                            )
                          )
                        )
                      )
                    )
                  )
                )
              )
              results
            )
          )
        )
      )
    )
  )
)

;;; 返回 (list totalCount totalLen closedCount totalArea layerList compositeClosedCount)
;;; layerList 每项格式: (list layerName objCnt len closedCnt area)
(defun cbt:compute-stat (ss / i ent ed etype lay obj endParam len area hasLen hasArea
                            totalCnt totalLen closedCnt totalArea layerMap entry
                            openCurves compLoops loopItem cLay cArea)
  (setq totalCnt 0 totalLen 0.0 closedCnt 0 totalArea 0.0 layerMap '() openCurves '() i 0)
  (while (< i (sslength ss))
    (setq ent (ssname ss i)
          ed (entget ent)
          etype (cdr (assoc 0 ed))
          lay (cdr (assoc 8 ed))
          obj (vlax-ename->vla-object ent)
          hasLen nil hasArea nil len 0.0 area 0.0)
    (if (or (= etype "LINE") (= etype "LWPOLYLINE") (= etype "POLYLINE")
            (= etype "ARC") (= etype "CIRCLE") (= etype "ELLIPSE") (= etype "SPLINE"))
      (progn
        (setq endParam (vl-catch-all-apply 'vlax-curve-getendparam (list ent)))
        (if (numberp endParam)
          (progn
            (setq len (vl-catch-all-apply 'vlax-curve-getdistatparam (list ent endParam)))
            (if (and (numberp len) (>= len 0.0))
              (setq hasLen T)
              (setq len 0.0)
            )
          )
        )
        (if (cbt:is-closed-curve ent etype obj)
          (progn
            (setq area (vl-catch-all-apply 'vlax-curve-getarea (list ent)))
            (if (and (numberp area) (> (abs area) 0.0))
              (setq area (abs area) hasArea T)
              (setq area 0.0)
            )
          )
          (if hasLen
            (setq openCurves (cons (list ent etype lay) openCurves))
          )
        )
      )
      (if (or (= etype "REGION") (= etype "HATCH"))
        (progn
          (setq area (vl-catch-all-apply 'vla-get-area (list obj)))
          (if (and (numberp area) (> (abs area) 0.0))
            (setq area (abs area) hasArea T)
            (setq area 0.0)
          )
        )
      )
    )
    (if (or hasLen hasArea)
      (progn
        (setq totalCnt (1+ totalCnt))
        (if hasLen  (setq totalLen (+ totalLen len)))
        (if hasArea (setq closedCnt (1+ closedCnt) totalArea (+ totalArea area)))
        (setq entry (assoc lay layerMap))
        (if entry
          (setq layerMap
            (subst
              (list lay
                    (1+ (nth 1 entry))
                    (+ (nth 2 entry) (if hasLen len 0.0))
                    (+ (nth 3 entry) (if hasArea 1 0))
                    (+ (nth 4 entry) (if hasArea area 0.0)))
              entry
              layerMap
            )
          )
          (setq layerMap
            (cons
              (list lay 1 (if hasLen len 0.0) (if hasArea 1 0) (if hasArea area 0.0))
              layerMap
            )
          )
        )
      )
    )
    (setq i (1+ i))
  )
  ;; 识别多条开放线段/圆弧/多段线围合形成的闭合图形面积
  (setq compLoops (cbt:extract-composite-areas (reverse openCurves)))
  (foreach loopItem compLoops
    (setq cLay (nth 0 loopItem) cArea (nth 1 loopItem))
    (setq closedCnt (1+ closedCnt)
          totalArea (+ totalArea cArea))
    (setq entry (assoc cLay layerMap))
    (if entry
      (setq layerMap
        (subst
          (list cLay
                (nth 1 entry)
                (nth 2 entry)
                (1+ (nth 3 entry))
                (+ (nth 4 entry) cArea))
          entry
          layerMap
        )
      )
      (setq layerMap
        (cons (list cLay 0 0.0 1 cArea) layerMap)
      )
    )
  )
  (setq layerMap
    (vl-sort layerMap '(lambda (a b) (> (nth 2 a) (nth 2 b))))
  )
  (list totalCnt totalLen closedCnt totalArea layerMap (length compLoops))
)

(defun cbt:write-stat-to-dwg (ptUcs statData / fac lf af lu au dec h ptWcs rot lines textBody item)
  (setq fac (cbt:stat-factors *cbt-stat-unit*)
        lf (nth 0 fac) af (nth 1 fac) lu (nth 2 fac) au (nth 3 fac)
        dec *cbt-stat-dec*
        h *cbt-stat-height*
        ptWcs (trans ptUcs 1 0)
        rot (angle '(0.0 0.0 0.0) (trans '(1.0 0.0 0.0) 1 0 T)))
  (setq lines
    (list
      (strcat "总长度: " (cbt:format-fixed (* (nth 1 statData) lf) dec) lu
              " (共 " (itoa (nth 0 statData)) " 个对象)")
      (strcat "闭合面积: " (cbt:format-fixed (* (nth 3 statData) af) dec) au
              " (闭合 " (itoa (nth 2 statData)) " 个)")
    )
  )
  (if (= *cbt-stat-with-lay* 1)
    (progn
      (setq lines (append lines (list "--- 按图层明细 ---")))
      (foreach item (nth 4 statData)
        (setq lines
          (append lines
            (list
              (strcat "[" (nth 0 item) "] 长度="
                      (cbt:format-fixed (* (nth 2 item) lf) dec) lu
                      ", 面积="
                      (cbt:format-fixed (* (nth 4 item) af) dec) au
                      " (" (itoa (nth 1 item)) "个)")
            )
          )
        )
      )
    )
  )
  (setq textBody (car lines))
  (foreach ln (cdr lines)
    (setq textBody (strcat textBody "\\P" ln))
  )
  (entmakex
    (list
      '(0 . "MTEXT")
      '(100 . "AcDbEntity")
      '(100 . "AcDbMText")
      (cons 10 ptWcs)
      (cons 40 h)
      '(71 . 1)
      (cons 50 rot)
      (cons 1 textBody)
    )
  )
)

(defun c:BSTAT (/ loop ss statData fac lf af lu au dclPath dclId res pt hTmp)
  (setq loop T)
  (while loop
    (setq loop nil)
    (princ "\n请选择要统计长度与闭合面积的对象（直线/多段线/圆弧/圆/椭圆/样条/面域/填充）: ")
    (setq ss (ssget '((0 . "LINE,LWPOLYLINE,POLYLINE,ARC,CIRCLE,ELLIPSE,SPLINE,REGION,HATCH"))))
    (if (not ss)
      (princ "\n已取消选择。")
      (progn
        (setq statData (cbt:compute-stat ss))
        (if (= (nth 0 statData) 0)
          (princ "\n未在所选对象中检测到可统计的长度或面积。")
          (progn
            (setq fac (cbt:stat-factors *cbt-stat-unit*)
                  lf (nth 0 fac) af (nth 1 fac) lu (nth 2 fac) au (nth 3 fac))
            (princ
              (strcat "\n[BSTAT] 共 " (itoa (nth 0 statData)) " 个对象 | 总长度 = "
                      (cbt:format-fixed (* (nth 1 statData) lf) *cbt-stat-dec*) lu
                      " | 闭合 " (itoa (nth 2 statData)) " 个"
                      (if (> (nth 5 statData) 0)
                        (strcat "（含多线段围合 " (itoa (nth 5 statData)) " 个）")
                        ""
                      )
                      "，总面积 = "
                      (cbt:format-fixed (* (nth 3 statData) af) *cbt-stat-dec*) au))

            (setq dclPath (cbt:ensure-dcl))
            (setq dclId (load_dialog dclPath))
            (if (or (< dclId 0) (not (new_dialog "cbt_bstat_dlg" dclId)))
              (princ "\n无法加载统计汇总对话框。")
              (progn
                (cbt:fill-list "unit"
                  '("原值 (长度x1, 面积x1)" "毫米->米 (长度/1000, 面积/10^6)" "厘米->米 (长度/100, 面积/10^4)"))
                (cbt:fill-list "dec" '("0 位" "1 位" "2 位" "3 位" "4 位" "5 位" "6 位"))

                (set_tile "unit" (itoa *cbt-stat-unit*))
                (set_tile "dec"  (itoa *cbt-stat-dec*))
                (set_tile "height" (rtos *cbt-stat-height* 2 3))
                (set_tile "with_layers" (itoa *cbt-stat-with-lay*))

                (defun cbt:refresh-stat-tiles (/ u d f lfc afc luf auf rows item)
                  (setq u (atoi (get_tile "unit"))
                        d (atoi (get_tile "dec"))
                        f (cbt:stat-factors u)
                        lfc (nth 0 f) afc (nth 1 f) luf (nth 2 f) auf (nth 3 f))
                  (set_tile "sum_cnt"
                    (strcat "共统计 " (itoa (nth 0 statData)) " 个对象（闭合图形 "
                            (itoa (nth 2 statData)) " 个"
                            (if (> (nth 5 statData) 0)
                              (strcat "[含多线段围合 " (itoa (nth 5 statData)) " 个]")
                              ""
                            )
                            "，涉及 " (itoa (length (nth 4 statData))) " 个图层）"))
                  (set_tile "sum_len"
                    (strcat "线段总长度: " (cbt:format-fixed (* (nth 1 statData) lfc) d) luf))
                  (set_tile "sum_area"
                    (strcat "闭合总面积: " (cbt:format-fixed (* (nth 3 statData) afc) d) auf))
                  (setq rows '())
                  (foreach item (nth 4 statData)
                    (setq rows
                      (cons
                        (strcat (nth 0 item) "  |  " (itoa (nth 1 item)) "个  |  长="
                                (cbt:format-fixed (* (nth 2 item) lfc) d) luf
                                "  |  闭合=" (itoa (nth 3 item))
                                "  |  面积=" (cbt:format-fixed (* (nth 4 item) afc) d) auf)
                        rows
                      )
                    )
                  )
                  (cbt:fill-list "layers" (reverse rows))
                )
                (cbt:refresh-stat-tiles)

                (action_tile "unit" "(cbt:refresh-stat-tiles)")
                (action_tile "dec"  "(cbt:refresh-stat-tiles)")

                (defun cbt:capture-stat-tiles (/ ht)
                  (setq *cbt-stat-unit*     (atoi (get_tile "unit"))
                        *cbt-stat-dec*      (atoi (get_tile "dec"))
                        *cbt-stat-with-lay* (atoi (get_tile "with_layers")))
                  (setq ht (atof (get_tile "height")))
                  (if (> ht 0.0) (setq *cbt-stat-height* ht))
                )

                (action_tile "reselect"  "(cbt:capture-stat-tiles) (done_dialog 2)")
                (action_tile "write_dwg" "(cbt:capture-stat-tiles) (done_dialog 1)")
                (action_tile "cancel"    "(cbt:capture-stat-tiles) (done_dialog 0)")

                (setq res (start_dialog))
                (unload_dialog dclId)

                (cond
                  ((= res 1)
                    (setq pt (getpoint "\n指定统计结果文字插入点: "))
                    (if (listp pt)
                      (progn
                        (cbt:write-stat-to-dwg pt statData)
                        (princ "\n已将长度与面积统计结果写入图纸。")
                      )
                    )
                  )
                  ((= res 2)
                    (setq loop T)
                  )
                )
              )
            )
          )
        )
      )
    )
  )
  (princ)
)

;;; ============================================================================
;;; 图纸自动清洗 DWG -> DXF -> DWG (BCLEAN)
;;; 兼容 AutoCAD 2004 - 2024：支持当前图纸一键清洗与文件夹批量脚本清洗
;;; ============================================================================

(defun cbt:browse-folder (prompt / shell folder self path)
  (setq path nil)
  (vl-catch-all-apply
    '(lambda ()
       (setq shell (vlax-create-object "Shell.Application"))
       (if shell
         (progn
           (setq folder (vlax-invoke shell 'BrowseForFolder 0 prompt 0 ""))
           (if folder
             (progn
               (setq self (vlax-get folder 'Self))
               (if self (setq path (vlax-get self 'Path)))
               (vlax-release-object self)
               (vlax-release-object folder)
             )
           )
           (vlax-release-object shell)
         )
       )
     )
  )
  path
)

(defun cbt:escape-lisp-str (s / i ch out)
  (setq out "" i 1)
  (while (<= i (strlen s))
    (setq ch (substr s i 1))
    (cond
      ((= ch "\\") (setq out (strcat out "\\\\")))
      ((= ch "\"") (setq out (strcat out "\\\"")))
      (T           (setq out (strcat out ch)))
    )
    (setq i (1+ i))
  )
  out
)

(defun cbt:ensure-dir (dir / norm parts cur p)
  (if (and dir (> (strlen dir) 0))
    (progn
      (setq norm (vl-string-translate "/" "\\" dir))
      (while (and (> (strlen norm) 3) (= (substr norm (strlen norm)) "\\"))
        (setq norm (substr norm 1 (1- (strlen norm))))
      )
      (if (not (vl-file-directory-p norm))
        (progn
          (setq cur "" p 1)
          (while (<= p (strlen norm))
            (if (= (substr norm p 1) "\\")
              (progn
                (if (and (> (strlen cur) 2) (not (vl-file-directory-p cur)))
                  (vl-mkdir cur)
                )
              )
            )
            (setq cur (strcat cur (substr norm p 1)))
            (setq p (1+ p))
          )
          (if (not (vl-file-directory-p norm)) (vl-mkdir norm))
        )
      )
    )
  )
)

(defun cbt:collect-dwgs (folder includeSub / res files dirs d sub)
  (setq res '())
  (if (and folder (vl-file-directory-p folder))
    (progn
      (setq folder (cbt:ensure-trailing-slash (vl-string-translate "/" "\\" folder)))
      (setq files (vl-directory-files folder "*.dwg" 1))
      (if files
        (foreach f files
          (setq res (cons (strcat folder f) res))
        )
      )
      (if (= includeSub 1)
        (progn
          (setq dirs (vl-directory-files folder nil -1))
          (if dirs
            (foreach d dirs
              (if (and (/= d ".") (/= d "..") (/= (strcase d) "BACKUP"))
                (progn
                  (setq sub (cbt:collect-dwgs (strcat folder d) 1))
                  (foreach item sub (setq res (cons item res)))
                )
              )
            )
          )
        )
      )
    )
  )
  (reverse res)
)

(defun cbt:resolve-clean-ver-tag (verIdx / acadVer maxIdx effIdx)
  (setq acadVer (atof (getvar "ACADVER")))
  (setq maxIdx
    (cond
      ((< acadVer 17.0) 0) ; AutoCAD 2004-2006 -> max 2004
      ((< acadVer 18.0) 1) ; AutoCAD 2007-2009 -> max 2007
      ((< acadVer 19.0) 2) ; AutoCAD 2010-2012 -> max 2010
      ((< acadVer 22.0) 3) ; AutoCAD 2013-2017 -> max 2013
      (T                4) ; AutoCAD 2018+     -> max 2018
    )
  )
  (setq effIdx (min verIdx maxIdx))
  (cond
    ((= effIdx 1) "2007")
    ((= effIdx 2) "2010")
    ((= effIdx 3) "2013")
    ((= effIdx 4) "2018")
    (T            "2004")
  )
)

(defun cbt:bclean-dialog (/ dclPath dclId res loop picked)
  (setq dclPath (cbt:ensure-dcl))
  (setq loop T res nil)
  (while loop
    (setq loop nil)
    (setq dclId (load_dialog dclPath))
    (if (or (< dclId 0) (not (new_dialog "cbt_bclean_dlg" dclId)))
      (progn
        (if (>= dclId 0) (unload_dialog dclId))
        (princ "\n无法加载图纸清洗对话框。")
        (setq res nil)
      )
      (progn
        (cbt:fill-list "scope" '("当前打开的图纸 (一键清洗)" "批量清洗整个文件夹中的 DWG"))
        (cbt:fill-list "outmode"
          '("原文件夹加后缀另存 (默认，原图不动)"
            "覆盖原图 (覆盖前自动备份到 Backup 文件夹)"
            "另存到指定文件夹"))
        (cbt:fill-list "ver"
          '("AutoCAD 2004 DWG (默认，兼容 2004-2024)"
            "AutoCAD 2007 DWG"
            "AutoCAD 2010 DWG"
            "AutoCAD 2013 DWG"
            "AutoCAD 2018 DWG (低版本自动适配)"))

        (set_tile "scope"   (itoa *cbt-clean-scope*))
        (set_tile "srcdir"  *cbt-clean-srcdir*)
        (set_tile "subdirs" (itoa *cbt-clean-subdirs*))
        (set_tile "outmode" (itoa *cbt-clean-outmode*))
        (set_tile "suffix"  (if (> (strlen *cbt-clean-suffix*) 0) *cbt-clean-suffix* "_clean"))
        (set_tile "outdir"  *cbt-clean-outdir*)
        (set_tile "ver"     (itoa *cbt-clean-ver*))
        (set_tile "purge"   (itoa *cbt-clean-purge*))
        (set_tile "audit"   (itoa *cbt-clean-audit*))
        (set_tile "del_dxf" (itoa *cbt-clean-deldxf*))

        (defun cbt:refresh-clean-modes (/ sc om)
          (setq sc (atoi (get_tile "scope"))
                om (atoi (get_tile "outmode")))
          (mode_tile "srcdir"     (if (= sc 1) 0 1))
          (mode_tile "browse_src" (if (= sc 1) 0 1))
          (mode_tile "subdirs"    (if (= sc 1) 0 1))
          (mode_tile "suffix"     (if (= om 1) 1 0))
          (mode_tile "outdir"     (if (= om 2) 0 1))
          (mode_tile "browse_out" (if (= om 2) 0 1))
        )
        (cbt:refresh-clean-modes)

        (action_tile "scope"   "(cbt:refresh-clean-modes)")
        (action_tile "outmode" "(cbt:refresh-clean-modes)")

        (defun cbt:capture-clean-tiles ()
          (setq *cbt-clean-scope*   (atoi (get_tile "scope"))
                *cbt-clean-srcdir*  (vl-string-trim " " (get_tile "srcdir"))
                *cbt-clean-subdirs* (atoi (get_tile "subdirs"))
                *cbt-clean-outmode* (atoi (get_tile "outmode"))
                *cbt-clean-suffix*  (vl-string-trim " " (get_tile "suffix"))
                *cbt-clean-outdir*  (vl-string-trim " " (get_tile "outdir"))
                *cbt-clean-ver*     (atoi (get_tile "ver"))
                *cbt-clean-purge*   (atoi (get_tile "purge"))
                *cbt-clean-audit*   (atoi (get_tile "audit"))
                *cbt-clean-deldxf*  (atoi (get_tile "del_dxf")))
        )

        (action_tile "browse_src" "(cbt:capture-clean-tiles) (done_dialog 2)")
        (action_tile "browse_out" "(cbt:capture-clean-tiles) (done_dialog 3)")
        (action_tile "accept"     "(cbt:capture-clean-tiles) (done_dialog 1)")
        (action_tile "cancel"     "(done_dialog 0)")

        (setq res (start_dialog))
        (unload_dialog dclId)

        (cond
          ((= res 2)
            (setq picked (cbt:browse-folder "选择包含要清洗 DWG 图纸的文件夹"))
            (if picked (setq *cbt-clean-srcdir* picked *cbt-clean-scope* 1))
            (setq loop T)
          )
          ((= res 3)
            (setq picked (cbt:browse-folder "选择清洗后 DWG 的输出文件夹"))
            (if picked (setq *cbt-clean-outdir* picked *cbt-clean-outmode* 2))
            (setq loop T)
          )
        )
      )
    )
  )
  (= res 1)
)

(defun cbt:resolve-clean-outpath (srcPath / dir base suf outDir cand)
  (setq dir  (cbt:ensure-trailing-slash (vl-filename-directory srcPath))
        base (vl-filename-base srcPath)
        suf  (cbt:sanitize-filename *cbt-clean-suffix*))
  (cond
    ((= *cbt-clean-outmode* 1)
      srcPath
    )
    ((= *cbt-clean-outmode* 2)
      (setq outDir (cbt:ensure-trailing-slash (vl-string-translate "/" "\\" *cbt-clean-outdir*)))
      (cbt:ensure-dir outDir)
      (setq cand (strcat outDir base suf ".dwg"))
      (if (= (strcase cand) (strcase srcPath))
        (strcat outDir base "_clean.dwg")
        cand
      )
    )
    (T
      (if (= (strlen suf) 0) (setq suf "_clean"))
      (strcat dir base suf ".dwg")
    )
  )
)

(defun cbt:backup-dwg (srcPath / dir base bakDir bakPath idx)
  (setq dir    (cbt:ensure-trailing-slash (vl-filename-directory srcPath))
        base   (vl-filename-base srcPath)
        bakDir (strcat dir "Backup\\"))
  (cbt:ensure-dir bakDir)
  (setq bakPath (strcat bakDir base "_bak.dwg") idx 1)
  (while (findfile bakPath)
    (setq bakPath (strcat bakDir base "_bak" (itoa idx) ".dwg")
          idx (1+ idx))
  )
  (vl-file-copy srcPath bakPath)
  bakPath
)

(defun cbt:write-purge-audit-lines (fp acadVer)
  (if (= *cbt-clean-purge* 1)
    (progn
      (write-line "_.-PURGE _A * _N" fp)
      (if (>= acadVer 17.0)
        (write-line "_.-PURGE _R * _N" fp)
      )
    )
  )
  (if (= *cbt-clean-audit* 1)
    (write-line "_.AUDIT _Y" fp)
  )
)

(defun c:BCLEAN (/ acadVer verTag srcPath outPath dxfPath scrPath fp files f oldFdia
                   needRegApps activeLower effectiveOut skippedOpen)
  (if (not (cbt:bclean-dialog))
    (princ "\n已取消图纸清洗。")
    (progn
      (setq acadVer (atof (getvar "ACADVER"))
            verTag  (cbt:resolve-clean-ver-tag *cbt-clean-ver*))
      (if (and (= *cbt-clean-outmode* 2) (= (strlen *cbt-clean-outdir*) 0))
        (princ "\n未指定输出文件夹，已取消。请重新运行 BCLEAN 并选择输出目录。")
        (cond
          ;; ---- 模式 0：一键清洗当前打开的图纸 ----
          ((= *cbt-clean-scope* 0)
            (if (= (getvar "DWGTITLED") 0)
              (princ "\n当前图纸尚未保存，请先保存后再执行 BCLEAN。")
              (progn
                (setq srcPath (strcat (cbt:ensure-trailing-slash (getvar "DWGPREFIX")) (getvar "DWGNAME")))
                (setq effectiveOut (cbt:resolve-clean-outpath srcPath))
                (if (= (strcase effectiveOut) (strcase srcPath))
                  (progn
                    ;; 当前图纸正被 AutoCAD 锁定，AutoLISP 模式下自动改存为 _clean 后缀防止冲突
                    (setq effectiveOut (strcat (cbt:ensure-trailing-slash (vl-filename-directory srcPath))
                                               (vl-filename-base srcPath) "_clean.dwg"))
                    (princ "\n提示：当前图纸处于打开锁定状态，已自动改存为 _clean 后缀新文件（如需覆盖原图，请先关闭该图并在批量文件夹模式中执行）。")
                  )
                )
                (setq dxfPath
                  (if (= *cbt-clean-deldxf* 1)
                    (vl-filename-mktemp "cbt_clean" nil ".dxf")
                    (strcat (cbt:ensure-trailing-slash (vl-filename-directory effectiveOut))
                            (vl-filename-base effectiveOut) ".dxf")
                  )
                )
                (if (findfile dxfPath) (vl-file-delete dxfPath))
                (setq oldFdia (getvar "FILEDIA"))
                (setvar "FILEDIA" 0)
                (if (= *cbt-clean-purge* 1)
                  (progn
                    (command "_.-PURGE" "_A" "*" "_N")
                    (if (>= acadVer 17.0) (command "_.-PURGE" "_R" "*" "_N"))
                  )
                )
                (if (= *cbt-clean-audit* 1)
                  (command "_.AUDIT" "_Y")
                )
                (command "_.DXFOUT" dxfPath "_V" verTag "16")
                (setvar "FILEDIA" oldFdia)

                (if (not (findfile dxfPath))
                  (princ "\n导出中间 DXF 失败，请检查当前图纸状态或目录写入权限。")
                  (progn
                    (setq scrPath (vl-filename-mktemp "cbt_clean" nil ".scr"))
                    (setq fp (open scrPath "w"))
                    (write-line "FILEDIA 0" fp)
                    (write-line "CMDDIA 0" fp)
                    (write-line (strcat "_.OPEN \"" dxfPath "\"") fp)
                    (cbt:write-purge-audit-lines fp acadVer)
                    (write-line (strcat "(if (findfile \"" (cbt:escape-lisp-str effectiveOut)
                                        "\") (vl-file-delete \"" (cbt:escape-lisp-str effectiveOut) "\"))") fp)
                    (write-line (strcat "_.SAVEAS " verTag " \"" effectiveOut "\"") fp)
                    (if (= *cbt-clean-deldxf* 1)
                      (write-line (strcat "(if (findfile \"" (cbt:escape-lisp-str dxfPath)
                                          "\") (vl-file-delete \"" (cbt:escape-lisp-str dxfPath) "\"))") fp)
                    )
                    (write-line "(if (> (getvar \"DBMOD\") 0) (command \"_.CLOSE\" \"_Y\") (command \"_.CLOSE\"))" fp)
                    (write-line "FILEDIA 1" fp)
                    (write-line "CMDDIA 1" fp)
                    (write-line (strcat "(princ \"\\n[BCLEAN] 当前图纸清洗完成，输出文件: "
                                        (cbt:escape-lisp-str effectiveOut) "\\n\") (princ)") fp)
                    (close fp)
                    (princ (strcat "\n[BCLEAN] 正在自动从 DXF 重建并保存为 AutoCAD " verTag " DWG..."))
                    (command "_.SCRIPT" scrPath)
                  )
                )
              )
            )
          )

          ;; ---- 模式 1：批量清洗整个文件夹 ----
          (T
            (if (or (= (strlen *cbt-clean-srcdir*) 0) (not (vl-file-directory-p *cbt-clean-srcdir*)))
              (princ "\n未选择有效的源文件夹，请重新运行 BCLEAN。")
              (progn
                (setq files (cbt:collect-dwgs *cbt-clean-srcdir* *cbt-clean-subdirs*))
                (if (not files)
                  (princ "\n所选文件夹中未找到 DWG 图纸。")
                  (progn
                    (setq activeLower
                      (if (= (getvar "DWGTITLED") 1)
                        (strcase (strcat (cbt:ensure-trailing-slash (getvar "DWGPREFIX")) (getvar "DWGNAME")))
                        ""
                      )
                    )
                    (setq scrPath (vl-filename-mktemp "cbt_batch_clean" nil ".scr"))
                    (setq fp (open scrPath "w") skippedOpen 0)
                    (write-line "FILEDIA 0" fp)
                    (write-line "CMDDIA 0" fp)

                    (foreach f files
                      (if (= (strcase f) activeLower)
                        (setq skippedOpen (1+ skippedOpen))
                        (progn
                          (setq outPath (cbt:resolve-clean-outpath f))
                          (if (= *cbt-clean-outmode* 1)
                            (cbt:backup-dwg f)
                          )
                          (setq dxfPath
                            (if (= *cbt-clean-deldxf* 1)
                              (strcat (cbt:ensure-trailing-slash (vl-filename-directory f))
                                      (vl-filename-base f) "_cbt_tmp.dxf")
                              (strcat (cbt:ensure-trailing-slash (vl-filename-directory outPath))
                                      (vl-filename-base outPath) ".dxf")
                            )
                          )
                          (if (findfile dxfPath) (vl-file-delete dxfPath))

                          ;; 1) 打开原 DWG -> Purge/Audit -> DXFOUT -> 关闭
                          (write-line (strcat "_.OPEN \"" f "\"") fp)
                          (cbt:write-purge-audit-lines fp acadVer)
                          (write-line (strcat "(if (findfile \"" (cbt:escape-lisp-str dxfPath)
                                              "\") (vl-file-delete \"" (cbt:escape-lisp-str dxfPath) "\"))") fp)
                          (write-line (strcat "_.DXFOUT \"" dxfPath "\" _V " verTag " 16") fp)
                          (write-line "(if (> (getvar \"DBMOD\") 0) (command \"_.CLOSE\" \"_Y\") (command \"_.CLOSE\"))" fp)

                          ;; 2) 打开 DXF -> Purge/Audit -> 删除目标旧文件 -> SAVEAS -> 删临时 DXF -> 关闭
                          (write-line (strcat "_.OPEN \"" dxfPath "\"") fp)
                          (cbt:write-purge-audit-lines fp acadVer)
                          (write-line (strcat "(if (findfile \"" (cbt:escape-lisp-str outPath)
                                              "\") (vl-file-delete \"" (cbt:escape-lisp-str outPath) "\"))") fp)
                          (write-line (strcat "_.SAVEAS " verTag " \"" outPath "\"") fp)
                          (if (= *cbt-clean-deldxf* 1)
                            (write-line (strcat "(if (findfile \"" (cbt:escape-lisp-str dxfPath)
                                                "\") (vl-file-delete \"" (cbt:escape-lisp-str dxfPath) "\"))") fp)
                          )
                          (write-line "(if (> (getvar \"DBMOD\") 0) (command \"_.CLOSE\" \"_Y\") (command \"_.CLOSE\"))" fp)
                        )
                      )
                    )

                    (write-line "FILEDIA 1" fp)
                    (write-line "CMDDIA 1" fp)
                    (write-line (strcat "(princ \"\\n[BCLEAN] 批量清洗脚本执行完毕，共处理 "
                                        (itoa (- (length files) skippedOpen)) " 张图纸（目标版本 AutoCAD "
                                        verTag " DWG）。\\n\") (princ)") fp)
                    (close fp)
                    (if (> skippedOpen 0)
                      (princ "\n提示：已自动跳过当前正在打开的图纸（可用「当前打开图纸」模式单独清洗）。")
                    )
                    (princ (strcat "\n[BCLEAN] 开始批量清洗 " (itoa (- (length files) skippedOpen))
                                   " 张图纸（目标版本 AutoCAD " verTag " DWG）..."))
                    (command "_.SCRIPT" scrPath)
                  )
                )
              )
            )
          )
        )
      )
    )
  )
  (princ)
)

;;; ============================================================================
;;; 经典顶部菜单栏自动挂载与一键卸载 (兼容 AutoCAD 2004 - 2024)
;;; ============================================================================

(defun cbt:get-main-menus (/ acad groups grp)
  (setq acad (vlax-get-acad-object))
  (setq groups (vla-get-menugroups acad))
  (setq grp (vl-catch-all-apply 'vla-item (list groups "ACAD")))
  (if (vl-catch-all-error-p grp)
    (setq grp (vl-catch-all-apply 'vla-item (list groups 0)))
  )
  (if (and grp (not (vl-catch-all-error-p grp)))
    (vla-get-menus grp)
    nil
  )
)

(defun cbt:install-menu (/ menus menu oldCnt i item menuBar)
  (vl-catch-all-apply
    '(lambda ()
       (setq menus (cbt:get-main-menus))
       (if menus
         (progn
           (setq menu (vl-catch-all-apply 'vla-item (list menus "CAD批打编号")))
           (if (vl-catch-all-error-p menu)
             (setq menu (vla-add menus "CAD批打编号"))
             (progn
               (setq oldCnt (vla-get-count menu) i 0)
               (while (< i oldCnt)
                 (setq item (vl-catch-all-apply 'vla-item (list menu 0)))
                 (if (and item (not (vl-catch-all-error-p item)))
                   (vl-catch-all-apply 'vla-delete (list item))
                 )
                 (setq i (1+ i))
               )
             )
           )
           (if (and menu (not (vl-catch-all-error-p menu)))
             (progn
               (vla-addmenuitem menu 0 "通用批量打印 (BPLOT)" "\003\003_BPLOT ")
               (vla-addmenuitem menu 1 "逐点批量编号 (BNUM)" "\003\003_BNUM ")
               (vla-addmenuitem menu 2 "坐标引线标注 (BCOORD)" "\003\003_BCOORD ")
               (vla-addmenuitem menu 3 "长度面积统计 (BSTAT)" "\003\003_BSTAT ")
               (vla-addmenuitem menu 4 "图纸清洗 DWG↔DXF (BCLEAN)" "\003\003_BCLEAN ")
               (vla-addseparator menu 5)
               (vla-addmenuitem menu 6 "卸载插件" "\003\003_BPLOT_UNINSTALL ")
               (if (= (vla-get-onmenubar menu) :vlax-false)
                 (progn
                   (setq menuBar (vla-get-menubar (vlax-get-acad-object)))
                   (vla-insertinmenubar menu (1+ (vla-get-count menuBar)))
                 )
               )
             )
           )
         )
       )
     )
  )
)

(defun cbt:remove-menu (/ menus menu)
  (vl-catch-all-apply
    '(lambda ()
       (setq menus (cbt:get-main-menus))
       (if menus
         (progn
           (setq menu (vl-catch-all-apply 'vla-item (list menus "CAD批打编号")))
           (if (and menu (not (vl-catch-all-error-p menu)))
             (vla-removefrommenubar menu)
           )
         )
       )
     )
  )
)

(defun c:BPLOT_UNINSTALL (/ localApp setupExe)
  (cbt:remove-menu)
  (setq localApp (getenv "LOCALAPPDATA"))
  (if (not localApp) (setq localApp (getenv "APPDATA")))
  (setq setupExe (if localApp (strcat localApp "\\CadBatchTool\\CadBatchToolSetup.exe") ""))
  (if (and (> (strlen setupExe) 0) (findfile setupExe))
    (progn
      (princ "\n已移除菜单栏，正在启动卸载程序清理自动加载项与文件...")
      (startapp setupExe "--uninstall")
    )
    (princ "\n已移除「CAD批打编号」菜单栏。如曾手动添加到 APPLOAD 启动组，请在 APPLOAD 启动组中将其删除。")
  )
  (princ)
)

(cbt:install-menu)
(princ "\n[CadBatchTool] 已加载！顶部菜单「CAD批打编号」已就绪，可用命令: BPLOT / BNUM / BCOORD / BSTAT / BCLEAN / BPLOT_UNINSTALL\n")
(princ)
