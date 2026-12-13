;;; ------------------------------------------------------------------
;;; LNF  -  Layout Name Field
;;;
;;; Links a Text / MText / Attribute to the NAME of a chosen layout.
;;; The text holds a live field that points at the layout object, so
;;; if the layout is renamed the text follows after REGEN / UPDATEFIELD.
;;;
;;; Usage:
;;;   APPLOAD -> LayoutNameField.lsp
;;;   LNF  -> pick the layout from the list -> select the text
;;;
;;; If the selected text already contains a field (e.g. the CTAB field),
;;; only that field is replaced and the rest of the text is kept.
;;; ------------------------------------------------------------------
(vl-load-com)

;; ObjectID as string (works on 32 and 64 bit)
(defun lnf:objid (doc obj / util)
  (setq util (vla-get-utility doc))
  (if (vlax-method-applicable-p util 'getobjectidstring)
    (vla-getobjectidstring util obj :vlax-false)
    (itoa (vla-get-objectid obj))
  )
)

;; All paper-space layouts, sorted by tab order
(defun lnf:layouts (doc / lst)
  (vlax-for lay (vla-get-layouts doc)
    (if (/= (strcase (vla-get-name lay)) "MODEL")
      (setq lst (cons (cons (vla-get-taborder lay) lay) lst))
    )
  )
  (mapcar 'cdr (vl-sort lst '(lambda (a b) (< (car a) (car b)))))
)

;; Command-line list: prints the layouts numbered, user types the number
(defun lnf:pickcmd (names / i n)
  (princ "\n--- Layouts ---")
  (setq i 0)
  (foreach nm names
    (setq i (1+ i))
    (princ (strcat "\n  " (itoa i) ".  " nm))
  )
  (textscr)
  (initget 6)
  (setq n (getint (strcat "\nLayout number [1-" (itoa (length names)) "]: ")))
  (graphscr)
  (cond
    ((null n) nil)
    ((> n (length names)) (princ "\nNumber out of range.") nil)
    (t (1- n))
  )
)

;; List-box dialog, returns the index of the chosen item or nil.
;; Falls back to the command-line list if the dialog cannot be shown.
(defun lnf:pick (names / dcl f id res idx ok)
  (setq dcl (strcat (getvar "TEMPPREFIX") "lnf_layouts.dcl"))
  (if (setq f (open dcl "w"))
    (progn
      (foreach ln
        '("lnf : dialog {"
          "  label = \"Select Layout\";"
          "  : list_box {"
          "    key = \"lst\";"
          "    width = 50;"
          "    height = 20;"
          "    allow_accept = true;"
          "  }"
          "  ok_cancel;"
          "}")
        (write-line ln f)
      )
      (close f)
      (setq id (load_dialog dcl))
    )
  )
  (if (and id (> id 0) (new_dialog "lnf" id))
    (progn
      (setq ok t)
      (start_list "lst")
      (mapcar 'add_list names)
      (end_list)
      (set_tile "lst" "0")
      (setq idx "0")
      (action_tile "lst" "(setq idx $value) (if (= $reason 4) (done_dialog 1))")
      (action_tile "accept" "(setq idx (get_tile \"lst\")) (done_dialog 1)")
      (action_tile "cancel" "(done_dialog 0)")
      (setq res (start_dialog))
    )
  )
  (if (and id (> id 0)) (unload_dialog id))
  (if (findfile dcl) (vl-file-delete dcl))
  (if ok
    (if (and (= res 1) idx (/= idx "")) (atoi idx))
    (progn
      (princ "\nDialog not available, using command-line list.")
      (lnf:pickcmd names)
    )
  )
)

;; Position (start end) of the first top-level field "%< ... >%" or nil
(defun lnf:fieldspan (str / i n depth start end)
  (setq i 1 n (strlen str) depth 0)
  (while (and (< i n) (not end))
    (cond
      ((= (substr str i 2) "%<")
       (if (= depth 0) (setq start i))
       (setq depth (1+ depth) i (+ i 2))
      )
      ((and (> depth 0) (= (substr str i 2) ">%"))
       (setq depth (1- depth) i (+ i 2))
       (if (= depth 0) (setq end (1- i)))
      )
      (t (setq i (1+ i)))
    )
  )
  (if (and start end) (list start end))
)

(defun c:LNF (/ *error* doc lays names idx lay fld sel ent obj typ code span mode new)
  (defun *error* (msg)
    (if doc (vla-endundomark doc))
    (if (not (wcmatch (strcase msg) "*CANCEL*,*QUIT*,*EXIT*"))
      (princ (strcat "\nError: " msg))
    )
    (princ)
  )
  (setq doc  (vla-get-activedocument (vlax-get-acad-object))
        lays (lnf:layouts doc)
        names (mapcar 'vla-get-name lays)
  )
  (cond
    ((null lays) (princ "\nNo layouts in this drawing."))
    ((null (setq idx (lnf:pick names))) (princ "\nCancelled."))
    (t
     (setq lay (nth idx lays))
     ;; uppercase like the original field; remove  \\f \"%tc1\"  to keep the case as is
     (setq fld (strcat "%<\\AcObjProp Object(%<\\_ObjId "
                       (lnf:objid doc lay)
                       ">%).Name \\f \"%tc1\">%"))
     ;; select the text
     (while
       (progn
         (setq sel (nentsel (strcat "\nSelect Text / MText / Attribute for layout ["
                                    (vla-get-name lay) "]: ")))
         (cond
           ((null sel) (princ "\nNothing selected.") nil)
           ((not (member (setq typ (cdr (assoc 0 (entget (setq ent (car sel))))))
                         '("TEXT" "MTEXT" "ATTRIB")))
            (princ (strcat "\n" typ " is not a Text / MText / Attribute, try again."))
            t)
           (t nil)
         )
       )
     )
     (if (and sel ent (member typ '("TEXT" "MTEXT" "ATTRIB")))
       (progn
         (vla-startundomark doc)
         (setq obj  (vlax-ename->vla-object ent)
               code (vl-catch-all-apply 'vla-fieldcode (list obj))
         )
         (if (vl-catch-all-error-p code) (setq code (vla-get-textstring obj)))
         (if (setq span (lnf:fieldspan code))
           ;; replace the existing field only
           (setq new (strcat (substr code 1 (1- (car span)))
                             fld
                             (substr code (1+ (cadr span)))))
           ;; no field yet: replace whole text or append to it
           (progn
             (initget "Replace Append")
             (setq mode (getkword "\nText has no field. [Replace/Append] <Append>: "))
             (setq new
               (if (= mode "Replace")
                 fld
                 (strcat code
                         (if (or (= code "") (wcmatch code "* ")) "" " ")
                         fld)
               )
             )
           )
         )
         (vla-put-textstring obj new)
         (vla-regen doc acallviewports)
         (vla-endundomark doc)
         (princ (strcat "\nText now linked to layout: " (vla-get-name lay)))
       )
     )
    )
  )
  (princ)
)

;; Same as LNF but always uses the command-line list (no dialog)
(defun c:LNFC (/ lnf:pick)
  (defun lnf:pick (names) (lnf:pickcmd names))
  (c:LNF)
)

(princ "\nLayoutNameField loaded. Type LNF (dialog) or LNFC (command line).")
(princ)
