;;; ------------------------------------------------------------------
;;; LFR  -  Layout Find & Replace  (dialog, one or many drawings)
;;; LFRC -  same thing on the command line, current drawing only
;;;
;;; LFR dialog:
;;;   Find what / Replace with / Match case
;;;   Find where:  Current drawing | All open drawings | Drawing files
;;;   Drawing files: Add File... / Add Folder... (+ subfolders) / Remove / Clear
;;;   Find         -> lists every layout whose name contains the text
;;;   Replace      -> renames only the rows selected in the results
;;;   Replace All  -> renames every row found
;;;
;;; Notes:
;;; - Closed drawings are opened in the background (ObjectDBX), renamed
;;;   and saved. Close them in AutoCAD first if you want that.
;;;   They are saved in the current AutoCAD DWG format.
;;; - Drawings that are open in AutoCAD are renamed but NOT saved:
;;;   save them yourself (the current drawing can be undone with U).
;;; - Before renaming a drawing, all its new names are checked
;;;   (invalid characters, existing names, duplicates). If one fails,
;;;   nothing in that drawing is renamed and the reason is shown.
;;; - Renaming is done in two passes, so swaps like -01 <-> -02 work.
;;; - Texts linked with LNF follow the new names after REGEN.
;;; ------------------------------------------------------------------
(vl-load-com)

;;; ---------------------------- helpers ------------------------------

;; position of OLD in STR (optionally case insensitive) or nil
(defun lfr:has (old str case)
  (vl-string-search (if case old (strcase old)) (if case str (strcase str)))
)

;; replace every occurrence of OLD in STR with NEW
(defun lfr:replall (new old str case / pos)
  (setq pos 0)
  (while (setq pos (vl-string-search (if case old (strcase old))
                                     (if case str (strcase str))
                                     pos))
    (setq str (strcat (substr str 1 pos) new (substr str (+ pos 1 (strlen old))))
          pos (+ pos (strlen new)))
  )
  str
)

;; t if NAME holds a character AutoCAD does not allow in layout names
(defun lfr:badname (name)
  (or (= name "")
      (vl-some '(lambda (c) (vl-string-search c name))
               '("<" ">" "/" "\\" "\"" ":" ";" "?" "*" "|" "," "=" "`"))
  )
)

;; layouts of DOC whose name contains FIND -> list of (old new), tab order
(defun lfr:scandoc (doc find repl case / out nm)
  (vlax-for l (vla-get-layouts doc)
    (setq nm (vla-get-name l))
    (if (and (/= (strcase nm) "MODEL") (lfr:has find nm case))
      (setq out (cons (list (vla-get-taborder l) nm (lfr:replall repl find nm case)) out))
    )
  )
  (mapcar 'cdr (vl-sort out '(lambda (a b) (< (car a) (car b)))))
)

;; rename layouts of DOC; JOBS = list of (old new)
;; returns 'ok or (err "message")
(defun lfr:rename (doc jobs / all others newn err i tmp)
  (vlax-for l (vla-get-layouts doc)
    (setq all (cons (cons (strcase (vla-get-name l)) l) all))
  )
  (setq newn   (mapcar '(lambda (j) (strcase (cadr j))) jobs)
        others (vl-remove-if
                 '(lambda (n) (member n (mapcar '(lambda (j) (strcase (car j))) jobs)))
                 (mapcar 'car all)))
  (foreach j jobs
    (cond
      ((not (assoc (strcase (car j)) all))
       (setq err (cons (strcat "not found \"" (car j) "\"") err)))
      ((lfr:badname (cadr j))
       (setq err (cons (strcat "invalid name \"" (cadr j) "\"") err)))
      ((> (strlen (cadr j)) 255)
       (setq err (cons (strcat "name too long \"" (cadr j) "\"") err)))
      ((member (strcase (cadr j)) others)
       (setq err (cons (strcat "already exists \"" (cadr j) "\"") err)))
      ((member (strcase (cadr j)) (cdr (member (strcase (cadr j)) newn)))
       (setq err (cons (strcat "duplicate \"" (cadr j) "\"") err)))
    )
  )
  (if err
    (list 'err (car (reverse err)))
    (progn
      ;; pass 1: temporary unique names
      (setq i 0)
      (foreach j jobs
        (setq i (1+ i))
        (while (assoc (strcase (setq tmp (strcat "LFR_TMP_" (itoa i)))) all)
          (setq i (1+ i))
        )
        (vla-put-name (cdr (assoc (strcase (car j)) all)) tmp)
      )
      ;; pass 2: final names
      (foreach j jobs
        (vla-put-name (cdr (assoc (strcase (car j)) all)) (cadr j))
      )
      'ok
    )
  )
)

;; open drawing with this full path, or nil
(defun lfr:findopen (path / res)
  (vlax-for d (vla-get-documents (vlax-get-acad-object))
    (if (= (strcase (vla-get-fullname d)) (strcase path)) (setq res d))
  )
  res
)

;; new ObjectDBX document or nil
(defun lfr:dbx (/ v o)
  (setq v (atoi (getvar "ACADVER")))
  (setq o (vl-catch-all-apply 'vla-getinterfaceobject
            (list (vlax-get-acad-object)
                  (if (< v 16) "ObjectDBX.AxDbDocument"
                      (strcat "ObjectDBX.AxDbDocument." (itoa v))))))
  (if (not (vl-catch-all-error-p o)) o)
)

;; run (FN doc kind) on SRC (a document object or a .dwg path)
;; kind = 'open (drawing open in AutoCAD) or 'dbx (opened in background)
;; returns FN's result or (err "message")
(defun lfr:withdoc (src fn / doc kind dbx r)
  (cond
    ((= (type src) 'VLA-OBJECT) (setq doc src kind 'open))
    ((setq doc (lfr:findopen src)) (setq kind 'open))
    ((not (findfile src)) (setq r (list 'err "file not found")))
    ((null (setq dbx (lfr:dbx))) (setq r (list 'err "ObjectDBX not available")))
    ((vl-catch-all-error-p (vl-catch-all-apply 'vla-open (list dbx src)))
     (vlax-release-object dbx)
     (setq r (list 'err "cannot open (in use by someone?)")))
    (t (setq doc dbx kind 'dbx))
  )
  (if doc
    (progn
      (setq r (vl-catch-all-apply fn (list doc kind)))
      (if (= kind 'dbx) (vlax-release-object doc))
      (if (vl-catch-all-error-p r) (list 'err (vl-catch-all-error-message r)) r)
    )
    r
  )
)

(defun lfr:iserr (r) (and (listp r) (= (car r) 'err)))

;; display name of a source
(defun lfr:srcname (s)
  (if (= (type s) 'STR)
    (strcat (vl-filename-base s) (cond ((vl-filename-extension s)) ("")))
    (vla-get-name s)
  )
)

;; all .dwg files in DIR (optionally subfolders)
(defun lfr:dwgs (dir sub / res)
  (setq dir (vl-string-right-trim "\\/" dir))
  (setq res (mapcar '(lambda (f) (strcat dir "\\" f)) (vl-directory-files dir "*.dwg" 1)))
  (if sub
    (foreach d (vl-remove-if '(lambda (x) (member x '("." ".."))) (vl-directory-files dir nil -1))
      (setq res (append res (lfr:dwgs (strcat dir "\\" d) sub)))
    )
  )
  res
)

;; Windows folder picker
(defun lfr:browsefolder (/ sh f p)
  (setq sh (vla-getinterfaceobject (vlax-get-acad-object) "Shell.Application"))
  (setq f (vl-catch-all-apply 'vlax-invoke-method
            (list sh 'BrowseForFolder 0 "Select folder with drawings" 0)))
  (if (and f (not (vl-catch-all-error-p f)))
    (progn
      (setq p (vlax-get-property (vlax-get-property f 'Self) 'Path))
      (vlax-release-object f)
    )
  )
  (vlax-release-object sh)
  (if (and p (vl-file-directory-p p)) p)
)

;;; ---------------------------- dialog -------------------------------

(defun lfr:writedcl (/ dcl f)
  (setq dcl (strcat (getvar "TEMPPREFIX") "lfr_dialog.dcl"))
  (if (setq f (open dcl "w"))
    (progn
      (foreach ln
        '("lfr : dialog {"
          "  label = \"Layout Find & Replace\";"
          "  : row {"
          "    : column {"
          "      : edit_box { label = \"Find what:\";    key = \"find\"; edit_width = 55; }"
          "      : edit_box { label = \"Replace with:\"; key = \"repl\"; edit_width = 55; }"
          "    }"
          "    : boxed_column { label = \"Options\";"
          "      : toggle { label = \"Match case\"; key = \"case\"; }"
          "    }"
          "  }"
          "  : boxed_radio_row { label = \"Find where\"; key = \"where\";"
          "    : radio_button { label = \"Current drawing\";   key = \"cur\"; }"
          "    : radio_button { label = \"All open drawings\"; key = \"open\"; }"
          "    : radio_button { label = \"Drawing files\";     key = \"files\"; }"
          "  }"
          "  : boxed_row { label = \"Drawing files\";"
          "    : list_box { key = \"flist\"; width = 90; height = 7; multiple_select = true; }"
          "    : column {"
          "      : button { label = \"Add File...\";   key = \"add\"; }"
          "      : button { label = \"Add Folder...\"; key = \"addf\"; }"
          "      : toggle { label = \"Include subfolders\"; key = \"sub\"; }"
          "      : button { label = \"Remove\"; key = \"rem\"; }"
          "      : button { label = \"Clear\";  key = \"clr\"; }"
          "    }"
          "  }"
          "  : text { label = \"Drawing  |  Layout  |  New name  |  Status\"; }"
          "  : list_box { key = \"res\"; width = 130; height = 15; multiple_select = true;"
          "               tabs = \"30 65 100\"; tab_truncate = true; }"
          "  : text { key = \"status\"; width = 130; }"
          "  : row {"
          "    : button { label = \"Find\";        key = \"bfind\"; is_default = true; }"
          "    : button { label = \"Replace\";     key = \"brepl\"; }"
          "    : button { label = \"Replace All\"; key = \"ball\"; }"
          "    : button { label = \"Close\";       key = \"cancel\"; is_cancel = true; }"
          "  }"
          "}")
        (write-line ln f)
      )
      (close f)
      dcl
    )
  )
)

(defun lfr:fill (key lst)
  (start_list key)
  (mapcar 'add_list lst)
  (end_list)
)

(defun lfr:modes (v)
  (foreach k '("flist" "add" "addf" "sub" "rem" "clr")
    (mode_tile k (if (= v "files") 0 1))
  )
)

;; read the tiles into the variables of c:LFR
(defun lfr:grab ()
  (setq find  (get_tile "find")
        repl  (get_tile "repl")
        case  (get_tile "case")
        where (get_tile "where")
        sub   (get_tile "sub"))
)

;; one line of the results list: (src name old new status)
(defun lfr:resline (x)
  (strcat (cadr x) "\t" (caddr x) "\t" (cadddr x) "\t" (cond ((nth 4 x)) ("")))
)

(defun lfr:sources (/ l)
  (cond
    ((= where "cur") (list adoc))
    ((= where "open")
     (vlax-for d (vla-get-documents (vlax-get-acad-object)) (setq l (cons d l)))
     (reverse l))
    (t files)
  )
)

(defun lfr:addfiles (lst)
  (foreach f lst
    (if (not (member (strcase f) (mapcar 'strcase files)))
      (setq files (append files (list f)))
    )
  )
  (setq status (strcat (itoa (length files)) " drawing(s) in the list."))
)

;; fill RES with every matching layout
(defun lfr:dofind (/ r n)
  (setq res nil)
  (cond
    ((= find "") (setq status "Type something in \"Find what\"."))
    ((and (= where "files") (null files)) (setq status "Add drawing files first."))
    (t
     (foreach s (lfr:sources)
       (setq r (lfr:withdoc s (function (lambda (doc kind)
                                          (lfr:scandoc doc find repl (= case "1"))))))
       (if (lfr:iserr r)
         (setq res (cons (list s (lfr:srcname s) "-" "-" (strcat "Error: " (cadr r))) res))
         (foreach p r
           (setq res (cons (list s (lfr:srcname s) (car p) (cadr p) nil) res))
         )
       )
     )
     (setq res (reverse res)
           n   (length (vl-remove-if '(lambda (x) (nth 4 x)) res)))
     (setq status (if (> n 0)
                    (strcat (itoa n) " layout(s) found. Select rows and press Replace, or press Replace All.")
                    "No layout name contains this text."))
    )
  )
)

;; rename the rows IDXS of RES (nil = all rows)
(defun lfr:doreplace (idxs / pend groups g r st done)
  (setq pend (if idxs (mapcar '(lambda (i) (nth i res)) idxs) res)
        pend (vl-remove-if '(lambda (x) (nth 4 x)) pend))
  (if (null pend)
    (setq status "Nothing to replace.")
    (progn
      ;; group rows by drawing
      (foreach x pend
        (if (setq g (assoc (car x) groups))
          (setq groups (subst (append g (list x)) g groups))
          (setq groups (append groups (list (list (car x) x))))
        )
      )
      (setq done 0)
      (foreach g groups
        (setq r (lfr:withdoc (car g)
                  (function
                    (lambda (doc kind / rr)
                      (if (equal doc adoc) (vla-startundomark doc))
                      (setq rr (lfr:rename doc (mapcar '(lambda (x) (list (caddr x) (cadddr x)))
                                                       (cdr g))))
                      (if (equal doc adoc)
                        (progn (vla-endundomark doc) (vla-regen doc acallviewports)))
                      (cond
                        ((lfr:iserr rr) rr)
                        ((= kind 'dbx) (vla-saveas doc (car g)) "Renamed + saved")
                        ((equal doc adoc) "Renamed")
                        (t "Renamed - save this drawing")
                      )
                    ))))
        (setq st (if (lfr:iserr r) (strcat "Error: " (cadr r)) r))
        (if (not (lfr:iserr r)) (setq done (+ done (length (cdr g)))))
        (foreach x (cdr g)
          (setq res (subst (list (car x) (cadr x) (caddr x) (cadddr x) st) x res))
        )
      )
      (setq status (strcat (itoa done) " layout(s) renamed. Check the Status column."))
    )
  )
)

(defun c:LFR (/ *error* adoc dcl id flag find repl case where sub files res sel fsel status f d)
  (defun *error* (msg)
    (if (and id (> id 0)) (unload_dialog id))
    (if (and dcl (findfile dcl)) (vl-file-delete dcl))
    (if (not (wcmatch (strcase msg) "*CANCEL*,*QUIT*,*EXIT*"))
      (princ (strcat "\nError: " msg))
    )
    (princ)
  )
  (setq adoc   (vla-get-activedocument (vlax-get-acad-object))
        find "" repl "" case "0" where "cur" sub "0"
        status "Type the text and press Find.")
  (if (or (null (setq dcl (lfr:writedcl)))
          (< (setq id (load_dialog dcl)) 0))
    (princ "\nCannot load the dialog. Use LFRC (command line).")
    (progn
      (setq flag 2)
      (while (> flag 1)
        (if (not (new_dialog "lfr" id))
          (progn (princ "\nCannot show the dialog. Use LFRC.") (setq flag 0))
          (progn
            (set_tile "find" find)
            (set_tile "repl" repl)
            (set_tile "case" case)
            (set_tile "where" where)
            (set_tile "sub" sub)
            (lfr:fill "flist" files)
            (lfr:fill "res" (mapcar 'lfr:resline res))
            (set_tile "status" status)
            (lfr:modes where)
            (action_tile "where"  "(lfr:modes $value)")
            (action_tile "add"    "(lfr:grab) (done_dialog 3)")
            (action_tile "addf"   "(lfr:grab) (done_dialog 4)")
            (action_tile "rem"    "(lfr:grab) (setq fsel (get_tile \"flist\")) (done_dialog 8)")
            (action_tile "clr"    "(lfr:grab) (done_dialog 9)")
            (action_tile "bfind"  "(lfr:grab) (done_dialog 7)")
            (action_tile "brepl"  "(lfr:grab) (setq sel (get_tile \"res\")) (done_dialog 5)")
            (action_tile "ball"   "(lfr:grab) (done_dialog 6)")
            (action_tile "cancel" "(done_dialog 0)")
            (setq flag (start_dialog))
            (cond
              ((= flag 3)
               (if (setq f (getfiled "Select drawing" (getvar "DWGPREFIX") "dwg" 0))
                 (lfr:addfiles (list f))))
              ((= flag 4)
               (if (setq d (lfr:browsefolder))
                 (lfr:addfiles (lfr:dwgs d (= sub "1")))))
              ((= flag 8)
               (if (and fsel (/= fsel ""))
                 (progn
                   (setq fsel (read (strcat "(" fsel ")")) f -1)
                   (setq files (vl-remove-if '(lambda (x) (member (setq f (1+ f)) fsel)) files))
                   (setq status (strcat (itoa (length files)) " drawing(s) in the list.")))))
              ((= flag 9) (setq files nil status "List cleared."))
              ((= flag 7) (lfr:dofind))
              ((= flag 5)
               (if (or (null sel) (= sel ""))
                 (setq status "Select rows in the results first (or press Replace All).")
                 (lfr:doreplace (read (strcat "(" sel ")")))))
              ((= flag 6)
               (lfr:dofind)
               (if res (lfr:doreplace nil)))
            )
          )
        )
      )
      (unload_dialog id)
    )
  )
  (if (and dcl (findfile dcl)) (vl-file-delete dcl))
  (princ)
)

;;; ------------------------ command-line version ----------------------

(defun c:LFRC (/ *error* doc find repl case jobs ans r)
  (defun *error* (msg)
    (if (not (wcmatch (strcase msg) "*CANCEL*,*QUIT*,*EXIT*"))
      (princ (strcat "\nError: " msg))
    )
    (princ)
  )
  (setq doc (vla-get-activedocument (vlax-get-acad-object)))
  (if (= "" (setq find (getstring t "\nFind what: ")))
    (princ "\nNothing to find.")
    (progn
      (setq repl (getstring t (strcat "\nReplace \"" find "\" with: ")))
      (initget "Yes No")
      (setq case (/= "No" (getkword "\nMatch case? [Yes/No] <Yes>: ")))
      (if (null (setq jobs (lfr:scandoc doc find repl case)))
        (princ (strcat "\nNo layout name contains \"" find "\"."))
        (progn
          (textscr)
          (princ "\n--- Preview ---")
          (foreach j jobs (princ (strcat "\n  " (car j) "  ->  " (cadr j))))
          (initget "Yes No")
          (setq ans (getkword (strcat "\nRename " (itoa (length jobs)) " layout(s)? [Yes/No] <Yes>: ")))
          (if (= ans "No")
            (princ "\nCancelled.")
            (progn
              (vla-startundomark doc)
              (setq r (lfr:rename doc jobs))
              (vla-endundomark doc)
              (vla-regen doc acallviewports)
              (if (lfr:iserr r)
                (princ (strcat "\nNothing renamed: " (cadr r)))
                (princ (strcat "\n" (itoa (length jobs)) " layout(s) renamed.")))
            )
          )
          (graphscr)
        )
      )
    )
  )
  (princ)
)

(princ "\nLayoutFindReplace loaded. LFR = dialog (multi-drawing), LFRC = command line.")
(princ)
