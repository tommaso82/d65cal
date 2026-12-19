# Mappa SDR e revisione delle misure

La mappa misura la risposta locale del display. Il modello predice XYZ a più livelli di grigio e verifica una combinazione di due controlli. Questa prima versione lascia la scelta delle mosse AutoCal al motore ADIO v1.2. Non carica automaticamente profili di altre sessioni.

## Prima prova

Nella pagina Calibrazione a stadi, lascia disattivata la casella **Samsung TV Reale** e premi **Mappa SDR · misura e ripristina** per provare il simulatore. Per il televisore, verifica ingresso e modalità, seleziona la sonda e la correzione, abilita la scrittura e seleziona **Samsung TV Reale**. La finestra di conferma elenca le variazioni previste.

La mappa usa lo stato presente all'avvio come centro. Se una sessione precedente si è chiusa con un ripristino non certificato, confronta lo stato con il backup originale prima di sceglierlo come riferimento. Lascia stabili impostazioni, dimensioni della finestra, sfondo, segnale e posizione della sonda. Sorveglia la prova reale.

| Modalità | Stimoli | Solo WB2 | WB2 e Backlight |
|---|---|---:|---:|
| Base | 30, 80, 100% | 45 patch | 51 patch |
| Estesa | 20, 30, 50, 80, 90, 100% | 90 patch | 102 patch |

I conteggi presuppongono controlli disponibili e nessuna ripetizione per instabilità. Ogni patch contiene più repliche. Il simulatore integrato espone solo il WB2 per la mappa. Il comando separato ignora gli stadi di AutoCal. Non regola CMS o WB20, anche se il backup completo può richiedere movimenti temporanei dei selettori.

1. D65Cal salva e verifica il backup e misura il punto di partenza.
2. Varia un solo controllo per volta, misura entrambe le direzioni e lo riporta al centro. Usa ±2 per Gain e Offset RGB e, se selezionato e disponibile, ±1 per la retroilluminazione. Vicino ai limiti riduce il passo simmetrico oppure esclude l'asse. La retroilluminazione è distinta da Brightness.
3. Prova insieme Gain B +1 e Offset B −1 se entrambi disponibili. Il modello non usa queste letture per il calcolo delle pendenze.
4. Rimisura lo stato iniziale per stimare la deriva. Avvia il ripristino con verifica anche in caso di interruzione. Se manca la certificazione, consulta il registro e il backup verificato. Il completamento delle letture da solo non conferma il ripristino.

## Lettura dei risultati

Il report HTML riporta per ogni livello la variazione per tacca di u′, v′ e Y. Il file `display-response.json` conserva lo stato di ogni prova, gli XYZ medi, gli identificatori di lettura, le sensibilità, gli errori di previsione e gli scostamenti al ritorno. `Complete` indica il completamento della misura e `Restored` l'esito del ripristino. Conserva l'intera cartella della sessione, inclusi condizioni, CSV e backup.

La Jacobiana stima la differenza tra le risposte positiva e negativa divisa per il doppio del passo. Le pendenze XYZ sono in unità fisiche per tacca. ΔY percentuale è relativo alla luminanza iniziale di quello stimolo. La previsione somma i contributi locali in XYZ e poi converte in u′v′. Le colonne mancanti e i passi fuori dal supporto misurato vengono rifiutati. I livelli indipendenti di AutoCal restano esclusi.

Confronta l'effetto con il rumore delle repliche, la deriva al ritorno e l'errore della prova combinata. σ non include la deriva tra patch. Un solo test combinato non caratterizza tutte le interazioni non lineari. Nessuna correzione automatica della retroilluminazione viene dedotta da questa prova.

## AutoCal ADIO SDR

Le normali sessioni registrano in `wb2-samples.json` anche le misure valide delle prove scartate, le letture incrociate e W100. L'ordine dei sei registri è Gain R, G, B seguito da Offset R, G, B. `ReadingId` collega le repliche ai CSV. `candidate-verification.json` conserva la valutazione prima della conferma o del ripristino. La valutazione effettiva del motore resta in `domain-verification.json`.

**ADIO · chiedi sui compromessi SDR** è facoltativo e disattivato all'avvio. Vale per ADIO WB2 SDR Relative Y con criteri predefiniti. Le guardie locali del solver restano attive. Nella verifica finale, un avviso fotometrico può arrivare all'operatore solo dopo una seconda serie con nuova misura del bianco. Servono verifiche complete, grigi migliorati oltre il margine di rumore, colori senza aumento di ΔE00 RMS e miglioramento complessivo per la serie che genera l'avviso. L'altra serie deve superare la verifica standard o rientrare anch'essa nella fascia di avviso.

I limiti sperimentali per chiedere una decisione sono |ΔW| ≤ 5%, peggioramento medio Y ≤ 2 punti percentuali ed EOTF ≤ 1,5 punti. Il messaggio mostra i risultati e gli errori per livello. **No** è la scelta predefinita e ripristina il backup. L'eventuale accettazione manuale è registrata separatamente e non trasforma in superata una verifica fallita. In dry-run il ripristino resta obbligatorio.

## Integrazione di altri display

Il modello `DisplayResponse` riceve controlli nominati con centro, intervallo, passo e operazione di modifica, più una funzione di misura. I driver hardware di AutoCal implementano `IVerifiedControlSession` per l'esclusione delle operazioni concorrenti, il backup e la certificazione. Il percorso WB2 corrente associa i primi sei controlli RGB del contratto D65Cal. `IPanelLightProbe` è opzionale e richiede una retroilluminazione con origine verificata e ripristino gestito dal driver. Per altri marchi serve un adattatore e il collegamento alla selezione dispositivo.
