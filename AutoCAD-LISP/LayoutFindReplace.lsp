;;; ------------------------------------------------------------------
;;; LFR  -  Layout Find & Replace
;;;
;;; Find a piece of text in layout names and replace it.
;;;   LFR -> Find text -> Replace with -> [All/Select] -> preview -> Yes
;;;
;;; - Replaces every occurrence inside each name (case sensitive).
;;; - Shows a preview before renaming and asks for confirmation.
;;; - Checks for invalid characters and duplicate names before touching
;;;   anything, and renames in two passes so swaps such as
;;;   -01 <-> -02 do not collide.
;;; - Texts linked with LNF follow the new names after REGEN.
;;; ------------------------------------------------------------------
(vl-load-com)

;; replace every occurrence of OLD in STR with NEW
(defun lfr:replall (new old str / pos)
  (setq pos 0)
  (while (setq pos (vl-string-search old str pos))
    (setq str (strcat (substr str 1 pos) new (substr str (+ pos 1 (strlen old))))
          pos (+ pos (strlen new)))
  )
  str
)

;; split STR on DELIM
(defun lfr:split (str delim / pos lst)
  (while (setq pos (vl-string-search delim str))
    (setq lst (cons (substr str 1 pos) lst)
          str (substr str (+ pos 1 (strlen delim))))
  )
  (reverse (cons str lst))
)

;; "1,3-5" -> (0 2 3 4)  (zero based, only valid indexes)
(defun lfr:parsenums (str maxn / res a b part rng)
  (foreach part (lfr:split (vl-string-trim " " str) ",")
    (setq part (vl-string-trim " " part))
    (if (setq rng (vl-string-search "-" part))
      (setq a (atoi (substr part 1 rng))
            b (atoi (substr part (+ rng 2))))
      (setq a (atoi part) b a)
    )
    (if (> a b) (setq a (+ a b) b (- a b) a (- a b)))
    (while (<= a b)
      (if (and (>= a 1) (<= a maxn) (not (member (1- a) res)))
        (setq res (cons (1- a) res))
      )
      (setq a (1+ a))
    )
  )
  (vl-sort res '<)
)

;; t if NAME holds a character AutoCAD does not allow in layout names
(defun lfr:badname (name / bad)
  (or (= name "")
      (vl-some '(lambda (c) (vl-string-search c name))
               '("<" ">" "/" "\\" "\"" ":" ";" "?" "*" "|" "," "=" "`"))
  )
)

;; all paper-space layouts sorted by tab order
(defun lfr:layouts (doc / lst)
  (vlax-for lay (vla-get-layouts doc)
    (if (/= (strcase (vla-get-name lay)) "MODEL")
      (setq lst (cons (cons (vla-get-taborder lay) lay) lst))
    )
  )
  (mapcar 'cdr (vl-sort lst '(lambda (a b) (< (car a) (car b)))))
)

(defun c:LFR (/ *error* doc lays names find repl scope idxs i
                todo jobs newnames others err ans tmp)
  (defun *error* (msg)
    (if doc (vla-endundomark doc))
    (if (not (wcmatch (strcase msg) "*CANCEL*,*QUIT*,*EXIT*"))
      (princ (strcat "\nError: " msg))
    )
    (princ)
  )
  (setq doc   (vla-get-activedocument (vlax-get-acad-object))
        lays  (lfr:layouts doc)
        names (mapcar 'vla-get-name lays))
  (cond
    ((null lays) (princ "\nNo layouts in this drawing."))
    ((= "" (setq find (getstring t "\nFind what: ")))
     (princ "\nNothing to find."))
    (t
     (setq repl (getstring t (strcat "\nReplace \"" find "\" with: ")))
     ;; scope
     (initget "All Select")
     (setq scope (getkword "\nApply to [All/Select] <All>: "))
     (if (= scope "Select")
       (progn
         (princ "\n--- Layouts ---")
         (setq i 0)
         (foreach nm names
           (setq i (1+ i))
           (princ (strcat "\n  " (itoa i) ".  " nm))
         )
         (textscr)
         (setq idxs (lfr:parsenums
                      (getstring (strcat "\nLayout numbers (e.g. 1,3,5-8) [1-"
                                         (itoa (length names)) "]: "))
                      (length names)))
       )
       (setq i -1 idxs (mapcar '(lambda (x) (setq i (1+ i))) names))
     )
     ;; build the jobs: (layout oldname newname)
     (foreach i idxs
       (if (vl-string-search find (nth i names))
         (setq jobs (cons (list (nth i lays)
                                (nth i names)
                                (lfr:replall repl find (nth i names)))
                          jobs))
       )
     )
     (setq jobs (reverse jobs))
     (if (null jobs)
       (princ (strcat "\nNo selected layout name contains \"" find "\"."))
       (progn
         ;; preview
         (textscr)
         (princ "\n--- Preview ---")
         (foreach j jobs
           (princ (strcat "\n  " (cadr j) "  ->  " (caddr j)))
         )
         ;; checks
         (setq newnames (mapcar '(lambda (j) (strcase (caddr j))) jobs)
               others   (vl-remove-if
                          '(lambda (n) (member n (mapcar '(lambda (j) (strcase (cadr j))) jobs)))
                          (mapcar 'strcase names)))
         (foreach j jobs
           (cond
             ((lfr:badname (caddr j))
              (setq err (cons (strcat "invalid name: \"" (caddr j) "\"") err)))
             ((> (strlen (caddr j)) 255)
              (setq err (cons (strcat "name too long: \"" (caddr j) "\"") err)))
             ((member (strcase (caddr j)) others)
              (setq err (cons (strcat "already exists: \"" (caddr j) "\"") err)))
             ((member (strcase (caddr j)) (cdr (member (strcase (caddr j)) newnames)))
              (setq err (cons (strcat "duplicate result: \"" (caddr j) "\"") err)))
           )
         )
         (if err
           (progn
             (princ "\n\nNothing renamed. Problems found:")
             (foreach e (reverse err) (princ (strcat "\n  - " e)))
           )
           (progn
             (initget "Yes No")
             (setq ans (getkword (strcat "\nRename " (itoa (length jobs))
                                         " layout(s)? [Yes/No] <Yes>: ")))
             (if (= ans "No")
               (princ "\nCancelled.")
               (progn
                 (vla-startundomark doc)
                 ;; pass 1: temporary unique names (avoids swap collisions)
                 (setq i 0)
                 (foreach j jobs
                   (setq i (1+ i))
                   (while (member (strcase (setq tmp (strcat "LFR_TMP_" (itoa i) "_"
                                                             (itoa (fix (* 1000 (rem (getvar "DATE") 1)))))))
                                  (mapcar 'strcase names))
                     (setq i (1+ i))
                   )
                   (vla-put-name (car j) tmp)
                 )
                 ;; pass 2: final names
                 (foreach j jobs (vla-put-name (car j) (caddr j)))
                 (vla-regen doc acallviewports)
                 (vla-endundomark doc)
                 (princ (strcat "\n" (itoa (length jobs)) " layout(s) renamed."))
               )
             )
           )
         )
       )
     )
    )
  )
  (graphscr)
  (princ)
)

(princ "\nLayoutFindReplace loaded. Type LFR to run.")
(princ)
