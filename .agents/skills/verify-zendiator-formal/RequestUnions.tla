---------------------------- MODULE RequestUnions ----------------------------
EXTENDS Naturals, FiniteSets, Sequences, Observations
VARIABLES node, depth, declared, duplicate, ok, call
vars == <<node, depth, declared, duplicate, ok, call>>
Forms == {"empty", "letter", "number"}
Tokens == {"none", "live", "cancelled"}
Modes == {"success", "fault", "deferred", "deferredFault"}

Expected(s) == CASE s = {} -> "A,B"
                 [] s = {1} -> "A,B,Left"
                 [] s = {2} -> "A,B,Right"
                 [] s = {1,2} -> "A,B,Left,Right"
                 [] s = {3} -> "A,B,C"
                 [] s = {1,3} -> "A,B,C,Left"
                 [] s = {2,3} -> "A,B,C,Right"
                 [] OTHER -> "A,B,C,Left,Right"

Init == /\ node = 0 /\ depth = 0 /\ declared = {} /\ duplicate = FALSE /\ ok = TRUE /\ call = 0

Configure(a) ==
    /\ call = 0 /\ depth < 4
    /\ LET child == 3 * node + a
           repeated == duplicate \/ (a # 3 /\ a \in declared)
           newSet == declared \cup {a}
           wanted == IF repeated THEN "rejected" ELSE Expected(newSet)
       IN /\ ok' = (Registrations[child] = wanted)
          /\ node' = child
          /\ duplicate' = repeated
          /\ declared' = newSet
    /\ depth' = depth + 1
    /\ UNCHANGED call
Dispatch == /\ node = 0 /\ call = 0 /\ call' \in DOMAIN Calls
            /\ UNCHANGED <<node, depth, declared, duplicate, ok>>
Next == (\E a \in 1..3 : Configure(a)) \/ Dispatch

InputCoverage ==
    /\ Len(Registrations) = 120
    /\ Len(Calls) = 36
    /\ {<<Calls[i].form, Calls[i].tokenKind, Calls[i].mode>> : i \in DOMAIN Calls}
       = Forms \X Tokens \X Modes
Registration == ok

Forwarding ==
    IF call = 0 THEN TRUE ELSE
    LET c == Calls[call]
        valid == c.form # "empty" /\ c.tokenKind # "cancelled"
        callbacks == CASE ~valid -> <<>>
                       [] c.form = "letter" -> <<"letterHook", "letterHandler">>
                       [] OTHER -> <<"numberHook", "numberHandler">>
        outcome == CASE c.form = "empty" -> "invalid"
                     [] c.tokenKind = "cancelled" -> "cancelled"
                     [] c.mode \in {"fault", "deferredFault"} -> "handlerFault"
                     [] c.form = "letter" -> "11"
                     [] OTHER -> "2"
    IN /\ c.events = callbacks /\ c.outcome = outcome
       /\ c.pending = (valid /\ c.mode \in {"deferred", "deferredFault"})
=============================================================================
