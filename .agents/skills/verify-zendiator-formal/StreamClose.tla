----------------------------- MODULE StreamClose -----------------------------
EXTENDS Naturals, Sequences, FiniteSets, StreamObservations
VARIABLES caseId, pos
Apis == {"enumeration", "sink"}
Flows == {"cold", "preCancelled", "empty", "early", "full", "openFault", "moveFault", "cancelNext", "cancelMove", "cancelStop"}
c == Streams[caseId]
events == c.events
Count(label) == Cardinality({j \in 1..pos : events[j] = label})
AtEnd == pos = Len(events)
HasSession == c.flow \notin {"cold", "preCancelled"}
HasLeaf == HasSession /\ c.flow # "openFault"
Opening == <<"session", "outer", "Byte", "Int16", "Int32", "Int64", "open">>
OpeningLabels == {"session", "outer", "Byte", "Int16", "Int32", "Int64", "open"}
Init == /\ caseId \in DOMAIN Streams /\ pos = 0
Next == /\ pos < Len(events) /\ pos' = pos + 1 /\ UNCHANGED caseId

StreamInputs ==
    /\ Len(Streams) = 80
    /\ {<<Streams[j].api, Streams[j].flow, Streams[j].delayed, Streams[j].cleanupFault>> : j \in DOMAIN Streams}
       = Apis \X Flows \X BOOLEAN \X BOOLEAN

Ownership ==
    /\ Count("acquire") <= Count("open") /\ Count("open") <= Count("session")
    /\ Count("close") <= Count("acquire") /\ Count("acquire") <= 1
    /\ Count("release") <= Count("session") /\ Count("session") <= 1
    /\ Count("ready") = IF pos = 0 THEN 0 ELSE 1
    /\ Count("wrongToken") = 0
    /\ IF pos > 0 /\ events[pos] \in {"move", "10", "20"}
       THEN Count("acquire") = 1 /\ Count("close") = 0 ELSE TRUE
    /\ IF Count("release") = 1 THEN Count("close") = Count("acquire") ELSE TRUE
    /\ IF Count("again") = 1 THEN Count("release") = Count("session") /\ Count("close") = Count("acquire") ELSE TRUE
    /\ IF AtEnd THEN Count("acquire") = Count("close") /\ Count("session") = Count("release") ELSE TRUE

Termination ==
    IF ~AtEnd THEN TRUE ELSE
    LET items == SelectSeq(events, LAMBDA e : e \in {"10", "20"})
        wanted == CASE c.flow = "full" -> <<"10", "20">>
                    [] c.flow \in {"early", "moveFault", "cancelNext", "cancelMove", "cancelStop"} -> <<"10">>
                    [] OTHER -> <<>>
        outcome == CASE c.cleanupFault /\ HasLeaf -> "cleanupFault"
                     [] c.flow \in {"moveFault", "openFault"} -> "sourceFault"
                     [] c.flow \in {"preCancelled", "cancelNext", "cancelMove"} -> "cancelled"
                     [] OTHER -> "ok"
    IN /\ c.outcome = outcome /\ items = wanted /\ c.pending = (c.delayed /\ HasLeaf)
       /\ SelectSeq(events, LAMBDA e : e \in OpeningLabels) = IF HasSession THEN Opening ELSE <<>>
       /\ Count("acquire") = IF HasLeaf THEN 1 ELSE 0
       /\ Count("again") = IF c.api = "enumeration" THEN 1 ELSE 0
       /\ IF c.api = "sink" THEN c.repeat = "na"
          ELSE IF c.cleanupFault /\ HasLeaf THEN c.repeat \in {"ok", "cleanupFault"} ELSE c.repeat = "ok"
       /\ CASE c.flow \in {"cold", "preCancelled", "openFault"} -> Count("move") = 0
            [] c.flow = "full" -> Count("move") = 3
            [] c.flow \in {"moveFault", "cancelMove"} -> Count("move") = 2
            [] c.flow = "cancelNext" -> Count("move") \in 1..2
            [] OTHER -> Count("move") = 1
=============================================================================
