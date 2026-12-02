---------------------------- MODULE RequestUnions ----------------------------
EXTENDS Naturals, FiniteSets, Sequences, Observations
VARIABLES node, depth, declared, frozen, ok, call
vars == <<node, depth, declared, frozen, ok, call>>
Forms == {"empty", "letter", "number"}
Tokens == {"none", "live", "cancelled"}
Modes == {"success", "fault", "deferred", "deferredFault"}

Fingerprints == <<Registrations[3], Registrations[6], Registrations[9], Registrations[18]>>
SetIndex(s) == 1 + (IF 1 \in s THEN 1 ELSE 0) + (IF 2 \in s THEN 2 ELSE 0)

Init == /\ node = 0 /\ depth = 0 /\ declared = {} /\ frozen = FALSE /\ ok = TRUE /\ call = 0

Configure(a) ==
    /\ call = 0 /\ depth < 4
    /\ LET child == 3 * node + a
           wanted == CASE frozen -> "rejected"
                       [] a = 3 -> Fingerprints[SetIndex(declared)]
                       [] a \in declared -> "rejected"
                       [] OTHER -> "added"
       IN /\ ok' = (Registrations[child] = wanted)
          /\ node' = child
    /\ depth' = depth + 1
    /\ declared' = IF frozen \/ a = 3 THEN declared ELSE declared \cup {a}
    /\ frozen' = (frozen \/ a = 3)
    /\ UNCHANGED call

Dispatch == /\ node = 0 /\ call = 0 /\ call' \in DOMAIN Calls
            /\ UNCHANGED <<node, depth, declared, frozen, ok>>
Next == (\E a \in 1..3 : Configure(a)) \/ Dispatch

InputCoverage ==
    /\ Len(Registrations) = 120
    /\ Len(Calls) = 36
    /\ {<<Calls[i].form, Calls[i].tokenKind, Calls[i].mode>> : i \in DOMAIN Calls}
       = Forms \X Tokens \X Modes
Registration ==
    /\ ok
    /\ Cardinality({Fingerprints[i] : i \in 1..4}) = 4
    /\ \A i \in 1..4 : Fingerprints[i] \notin {"added", "rejected"}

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
