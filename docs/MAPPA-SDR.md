# Mappa SDR e revisione delle misure

La mappa misura la risposta locale del display. Il modello predice XYZ a più livelli di grigio e verifica una combinazione di due controlli. La modalità sperimentale ADIO v2 usa questa mappa per scegliere una configurazione WB2 congiunta. ADIO v1.2 rimane disponibile separatamente.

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

Confronta l'effetto con il rumore delle repliche, la deriva al ritorno e l'errore della prova combinata. σ non include la deriva tra patch. Un solo test combinato non caratterizza tutte le interazioni non lineari. La mappa separata termina sempre con un tentativo di ripristino.

## AutoCal con ADIO v2

Nella pagina Calibrazione a stadi seleziona **ADIO v2 · scelta congiunta**. Questa opzione attiva anche ADIO WB2 e il bilanciamento a due punti. Le caselle per i tre livelli aggiuntivi e per la retroilluminazione valgono sia per la mappa separata sia per la scelta congiunta. Per isolare il WB2 durante il collaudo, disattiva EOTF, WB20 e CMS. **Dry-Run** esegue le prove e richiede il ripristino finale. **Avvia Calibrazione a Stadi** può mantenere sul televisore anche la variazione della retroilluminazione se autorizzata e accettata.

Il comando di mappatura separata è facoltativo. Con ADIO v2 il motore acquisisce la risposta nella fase WB2, dopo eventuali regolazioni EOTF. Può riutilizzare l'ultima mappa separata completata e ripristinata nella stessa istanza dell'app se corrispondono identità del backup, contesto, impostazioni di acquisizione, livelli, registri e passi. Una nuova misura di tutti i livelli controlla la deriva prima del riuso. Una variazione di EOTF o delle altre regolazioni rispetto al backup impedisce il riuso. Alla chiusura dell'app la cache viene persa. I file JSON sono diagnostici.

### Scelta e conferma

1. Il motore controlla la deriva al ritorno e l'errore della prova combinata. I limiti sperimentali sono 1,5 m-u′v′ e 1,5% di Y a ogni livello. Se la verifica fallisce o il budget è insufficiente, riparte dal centro con ADIO v1.2.
2. Enumera le regolazioni entro i passi caratterizzati. Con tutti i sei registri RGB a ±2 e la retroilluminazione a ±1 ci sono 46.875 configurazioni incluso il centro. Le previsioni devono migliorare sia il ΔE00 RMS sia la distanza RMS da D65 in u′v′ e rispettare le guardie fotometriche. Il punteggio è la radice della media di ΔE00² + 0,25 × (1000 Δu′v′)². In previsione si aggiungono una penalità per l'incertezza e una per il numero di controlli modificati.
3. Prova fisicamente fino a tre candidate. Confronta XYZ misurato e previsto, aggiorna localmente le sensibilità lungo la direzione provata e rivaluta le alternative. Un errore superiore a 2 m-u′v′ o 2% Y ferma la ricerca senza usare quel campione per l'aggiornamento. Il modello aggiornato resta limitato alla ricerca in corso.
4. Applica la migliore candidata misurata e la rimisura su tutti i livelli. Se la conferma fallisce torna al centro prima del tentativo con ADIO v1.2. Errori di comunicazione, misure invalide e cancellazione attivano il percorso di recupero. Le prove e le letture decisionali già spese vengono detratte dai limiti disponibili al motore successivo.
5. Il motore completa gli eventuali altri stadi selezionati. Le due serie di verifica indipendenti e il nuovo controllo del bianco rimangono decisivi. I valori scelti localmente possono essere scartati in questa fase.

La scansione ha un costo esplicito di 45–102 patch con tutti i controlli disponibili. Le sue 13 o 15 configurazioni perturbate consumano il budget delle prove WB2. Le letture di mappatura sono separate dalle 36 letture decisionali standard. Una mappa riutilizzata richiede solo il controllo ottico iniziale di 3 o 6 patch, conteggiato nel budget decisionale.

Il report HTML e `adio-joint.json` mostrano sorgente della mappa, configurazioni, previsioni, misure, esiti e ragione di un eventuale ritorno a v1.2. Le variazioni sono relative allo stato all'ingresso del WB2. `Selected` indica la selezione locale. Per conoscere l'esito sulla TV consulta lo stato finale del report e la verifica di ripristino. `Profile.Restored` riguarda soltanto la mappatura separata. In caso di riuso gli identificatori delle letture nel profilo si riferiscono alla sessione originale.

## AutoCal ADIO SDR

Le normali sessioni registrano in `wb2-samples.json` anche le misure valide delle prove scartate, le letture incrociate e W100. L'ordine dei sei registri è Gain R, G, B seguito da Offset R, G, B. `ReadingId` collega le repliche ai CSV. `candidate-verification.json` conserva la valutazione prima della conferma o del ripristino. La valutazione effettiva del motore resta in `domain-verification.json`.

**ADIO · chiedi sui compromessi SDR** è facoltativo e disattivato all'avvio. Vale per ADIO WB2 SDR Relative Y con criteri predefiniti. Le guardie locali del solver restano attive. Nella verifica finale, un avviso fotometrico può arrivare all'operatore solo dopo una seconda serie con nuova misura del bianco. Servono verifiche complete, grigi migliorati oltre il margine di rumore, colori senza aumento di ΔE00 RMS e miglioramento complessivo per la serie che genera l'avviso. L'altra serie deve superare la verifica standard o rientrare anch'essa nella fascia di avviso.

I limiti sperimentali per chiedere una decisione sono |ΔW| ≤ 5%, peggioramento medio Y ≤ 2 punti percentuali ed EOTF ≤ 1,5 punti. Il messaggio mostra i risultati e gli errori per livello. **No** è la scelta predefinita e ripristina il backup. L'eventuale accettazione manuale è registrata separatamente e non trasforma in superata una verifica fallita. In dry-run il ripristino resta obbligatorio.

## Integrazione di altri display

Il modello `DisplayResponse` riceve controlli nominati con centro, intervallo, passo e operazione di modifica, più una funzione di misura. I driver hardware di AutoCal implementano `IVerifiedControlSession` per l'esclusione delle operazioni concorrenti, il backup e la certificazione. Il percorso WB2 corrente associa i primi sei controlli RGB del contratto D65Cal. `IPanelLightProbe` è opzionale e richiede una retroilluminazione con origine verificata e ripristino gestito dal driver. Per altri marchi serve un adattatore e il collegamento alla selezione dispositivo.
