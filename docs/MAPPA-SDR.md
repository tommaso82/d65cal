# Mappa SDR e revisione delle misure

La mappa misura la risposta locale del display. Il modello predice XYZ a più livelli di grigio e verifica una combinazione di due controlli. La modalità sperimentale ADIO v2 usa questa mappa per scegliere una configurazione WB2 congiunta. ADIO v1.2 rimane disponibile separatamente.

## Prima prova

Apri **AutoCal** dalla barra inferiore. La pagina 7 mostra la destinazione scelta in **Meter**. Per una prova offline usa **Simulatore offline**. Per il televisore seleziona **Sonda ArgyllCMS + Pattern HDMI**, verifica sonda e correzione, poi associa il televisore e sblocca le scritture in **Display**. Con **Solo Pattern HDMI** o con il televisore bloccato l’avvio hardware è disabilitato.

Per testare il WB2 lascia **Bilanciamento del bianco**, **Mantieni il bianco misurato** e **Ripristina sempre (Dry-Run)** in SDR Relative Y. Controlla il riepilogo, poi premi **Avvia prova e ripristina**. La conferma per la TV mostra l’indirizzo, l’ingresso e la modalità letti al momento, il controllo del segnale e le regolazioni consentite. Anche la prova scrive temporaneamente sul televisore. Verifica sempre l’esito del ripristino.

| Profilo | Operazioni |
|---|---|
| Bilanciamento del bianco | WB2 e gestione della luce secondo la scelta in Luminanza |
| WB2 + CMS | Regola il WB2 e poi i sei colori. Esclude gamma, ombre e WB20 dalla ricerca |
| Rapida · WB2 | ADIO v1.2 in SDR, senza mappa e senza controllo luce |
| Scala di grigi | Gamma, ombre, WB2 e WB20 |
| Completa | Scala di grigi e CMS |
| Personalizzata | Scelta indipendente degli stadi |
| Caratterizzazione SDR | Misura la mappa RGB e ripristina il backup, con prova luce ±1 facoltativa sulla TV |

**Impostazioni avanzate** raccoglie motore WB2, livelli della mappa, nero finale, soglie e limiti di ricerca. Appaiono solo i controlli applicabili. HDR10 usa il motore classico. In SDR con ADIO v2 la mappa estesa a sei livelli è preselezionata.

In **Al termine** scegli una delle quattro politiche.

- **Ripristina sempre (Dry-Run)** ripristina il backup dopo la prova.
- **Mantieni se conforme** conserva soltanto una soluzione accettata e riconfermata.
- **Chiedi sui compromessi** richiede una decisione nei soli casi di avviso ammessi con ADIO SDR Relative Y. Mantiene automaticamente i risultati conformi.
- **Chiedi sempre** richiede una decisione anche sui risultati conformi. Se è già stato confermato un compromesso non ripete la domanda. Un risultato respinto dalle verifiche obbligatorie viene ripristinato direttamente.

## Quanto insistere con ADIO v2

In **AutoCal → Impostazioni avanzate → Ricerca ADIO v2** scegli quanto tempo dedicare alla ricerca. Il profilo **Rapida · WB2** nel menu principale continua a selezionare v1.2. La profondità **Rapida** in questa sezione mantiene il motore v2.

| Ricerca | Candidati per mappa | Passaggi WB2 | Passaggi CMS | Rifiniture | Minuti ricerca |
|---|---:|---:|---:|---:|---:|
| Rapida | 3 | 1 | 1 | 0 | 30 |
| Bilanciata (iniziale) | 8 | 3 | 3 | 1 | 90 |
| Approfondita | 20 | 5 | 5 | 3 | 180 |

Sono limiti massimi sperimentali. Puoi cambiare un singolo campo e passare a **Personalizzata**. Valori ammessi in ordine di tabella, 1–20, 1–5, 1–5, 0–3, 1–180. Il riepilogo prima dell’avvio mostra i limiti effettivi. Le condizioni di misura sul televisore determinano la durata reale.

- **Candidati per mappa** limita le proposte congiunte misurate per ciascuna mappa WB2 e per ciascun colore in ogni passaggio CMS. Prove di caratterizzazione, conferme e ripiego sono conteggiati separatamente. La ricerca scarta i candidati già provati nella stessa mappa, aggiorna le pendenze XYZ con una secante smorzata e si ferma dopo due tentativi consecutivi senza un miglioramento significativo, quando non vede ulteriori mosse utili o quando raggiunge il target.
- **Passaggi** limita le ricentrature successive a una correzione utile. In CMS ogni passaggio ricontrolla tutti i colori. Se un colore è già a posto, il motore può evitarne la nuova caratterizzazione.
- **Rifiniture** limita i tentativi di recupero con passo ridotto all’interno dei passaggi concessi. Con un solo passaggio non c’è spazio per un secondo tentativo. Il WB2 viene chiuso prima del CMS. I grigi di verifica e il ColorChecker restano esclusi dalla ricerca.
- **Minuti ricerca** vale anche a luce fissa. Scaduto il tempo si ripristina il backup. **Max prove Auto** in Targets rimane il tetto globale. Se le prove residue sono insufficienti, il motore può fermarsi prima e portare la migliore configurazione disponibile alla verifica. I limiti dei profili non aumentano automaticamente Max prove Auto.

Il report indica obiettivo raggiunto, assenza di mosse utili, rumore, stagnazione, limiti di ricerca o modello inattendibile. Il raggiungimento dell’obiettivo locale va sempre verificato sulla serie indipendente.

## WB2 + CMS in SDR con ADIO v2

Per la prima prova scegli **WB2 + CMS**, **Mantieni il bianco misurato** e **Ripristina sempre (Dry-Run)**. In **Impostazioni avanzate** usa **ADIO v2 · congiunto**. Puoi provare un solo passaggio WB2 per misurare il costo della sessione. Il limite **Passaggi WB2** riguarda solo il bianco. Lascia **Max prove Auto** a 180 in Targets. La soglia minima per questo percorso è 72, di cui 42 riservate al primo passaggio CMS. Una prova indica una configurazione, che può comportare più scritture e letture.

Il profilo iniziale di AutoCal continua a regolare solo il bianco. Anche **Personalizzata** con WB2 e CMS e **Completa** usano il nuovo CMS se selezioni ADIO v2 in SDR. Il WB20 rimane classico e richiede una selezione esplicita tramite profilo. Con CMS da solo, WB2 classico, v1.2 selezionato o HDR10, il CMS resta classico.

### Sequenza e motivi di arresto

1. La sessione conserva i valori presenti nel backup. Controlla prima eventuali divergenze da una prova precedente. Nessun azzeramento automatico. Terminate le regolazioni di bianco e luce, il motore misura 30%, 80% e 100%. Se al 30/80% il ΔE00 medio o massimo supera le soglie di avviso, oppure il bianco supera l’avviso in nit quando attivo, interrompe e ripristina. Senza target in nit usa 2 e 3 per media e massimo.
2. Il motore attiva il CMS, ricontrolla i tre grigi e tiene fissi WB e luce. Una deriva superiore a 0,75 millesimi in u′v′ o 1,5% di Y su un livello all’attivazione porta al ripristino. Queste soglie sperimentali vanno verificate sul pannello.
3. Per ciascun colore RGBCMY oltre ΔE00 1 al 75% di stimolo e 75% di saturazione, prova i tre comandi RGB a ±2 tacche entro i limiti del dispositivo. Dalle differenze XYZ stima una Jacobiana locale 3×3. Cerca insieme i tre valori interi, misura la proposta e la mantiene localmente solo se il vantaggio supera il rumore e 0,05 ΔE00.
4. Rilegge i sei colori e i tre grigi. Se i grigi si spostano, un altro colore peggiora oltre la tolleranza o l’RMS non migliora abbastanza, recupera i valori CMS precedenti e li ricontrolla. Il controllo incrociato avviene a fine passaggio. Il modello predittivo riguarda i tre registri del singolo colore. Se restano errori e budget, i passaggi successivi operano a ±1 sui colori residui. Le pendenze vengono riutilizzate solo se lo stato RGB e una nuova lettura concordano con il passaggio mantenuto. Una previsione errata di oltre il maggiore tra 1 ΔE00 e tre volte il margine di misura blocca l’aggiornamento. Se il modello resta inattendibile dopo le rifiniture consentite, il CMS può riconfermare una singola tacca già misurata come vantaggiosa. In assenza di questa misura mantiene il centro. Il motore v1.2 gestisce esclusivamente il WB2. Una variazione successiva di WB o retroilluminazione richiede una nuova sessione.
5. Le serie indipendenti contano 37 patch ciascuna, con sette grigi, sei colori al 56% di saturazione e 24 ColorChecker. Restano escluse dall’ottimizzazione. Una regressione di RMS o massimo oltre la tolleranza in uno dei due gruppi cromatici blocca il mantenimento. Restano in vigore i controlli su grigi, bianco ed EOTF. La soglia locale di 1 sui sei colori è un criterio di arresto della ricerca. I controlli indipendenti misurano la regressione rispetto alla partenza.

### Come leggere il collaudo

Le misure aggiuntive allungano la sessione. **Minuti ricerca** include il CMS nel ciclo in nit ed esclude le serie indipendenti e il ripristino. In Dry-Run confronta **Prima** con **Candidata** per giudicare la correzione. **Finale** segue il ripristino. Controlla sempre `FullCertified` in `restore-verification.json` sulla TV prima di riprovare.

In `report.html` cerca **ADIO v2 · CMS**. In `adio-cms.json` le voci `Limits`, `StopReason` e `Fits[].Attempts` documentano limiti, motivi e singoli tentativi. Trovi i registri iniziali, le pendenze XYZ, gli ID delle letture, le previsioni, i valori misurati e i motivi delle decisioni. `Fits[].Selected` indica una scelta locale. `SelectedPass` indica il passaggio confermato sulla griglia di lavoro, con 0 per il centro iniziale. `Accepted` e `Restored` descrivono l’esito della sessione. Conserva l’intera cartella della prova.

## Caratterizzazione separata

Scegli **Caratterizzazione SDR**, controlla i livelli in **Impostazioni avanzate** e premi **Misura e ripristina**. Questa procedura è facoltativa.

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

Per la ricerca congiunta senza target in nit seleziona **ADIO v2 · congiunto** nelle impostazioni avanzate e scegli **Lascia fissa la luce** oppure **Luce congiunta ±1** su hardware reale. Per l’ottimizzazione iterativa con controllo in nit vedi [Target SDR in nit](#target-sdr-in-nit).

Il comando di mappatura separata è facoltativo. Con ADIO v2 il motore acquisisce la risposta nella fase WB2, dopo eventuali regolazioni EOTF. Può riutilizzare l'ultima mappa separata completata e ripristinata nella stessa istanza dell'app se corrispondono identità del backup, contesto, impostazioni di acquisizione, livelli, registri e passi. Una nuova misura di tutti i livelli controlla la deriva prima del riuso. Una variazione di EOTF o delle altre regolazioni rispetto al backup impedisce il riuso. Alla chiusura dell'app la cache viene persa. I file JSON sono diagnostici.

### Scelta e conferma

1. Il motore controlla la deriva al ritorno e l'errore della prova combinata. I limiti sperimentali sono 1,5 m-u′v′ e 1,5% di Y a ogni livello. Se la verifica fallisce, il motore può rimappare a ±1 prima di valutare il ripiego. Una previsione errata su una candidata restringe la rimappatura ai comandi coinvolti e alla coppia di controllo Gain B e Offset B.
2. Enumera le regolazioni entro i passi caratterizzati. Con tutti i sei registri RGB a ±2 e la retroilluminazione a ±1 ci sono 46.875 configurazioni incluso il centro. Le previsioni devono migliorare sia il ΔE00 RMS sia la distanza RMS da D65 in u′v′ e rispettare le guardie fotometriche. Il punteggio è la radice della media di ΔE00² + 0,25 × (1000 Δu′v′)². In previsione si aggiungono una penalità per l'incertezza e una per il numero di controlli modificati.
3. Prova le candidate entro il limite scelto. Confronta XYZ misurato e previsto, aggiorna localmente le sensibilità lungo la direzione provata e rivaluta le alternative. Un errore superiore a 2 m-u′v′ o 2% Y ferma la ricerca senza usare quel campione per l'aggiornamento. Il modello aggiornato resta limitato alla ricerca in corso.
4. Applica la migliore candidata misurata e la rimisura su tutti i livelli. Se la conferma fallisce, torna al centro della mappa. Il ripiego su v1.2 è ammesso solo per modello inattendibile, senza una soluzione v2 già riconfermata e con budget residuo. Vale anche nel ciclo in nit, dove il risultato viene rivalutato rispetto al miglior passaggio e al target di luminosità. Il semplice esaurimento dei candidati non attiva v1.2. Errori di comunicazione, misure invalide e cancellazione attivano il percorso di recupero. Le prove e le letture decisionali già spese vengono detratte dai limiti disponibili al motore successivo.
5. Il motore completa gli eventuali altri stadi selezionati. Le due serie di verifica indipendenti e il nuovo controllo del bianco rimangono decisivi. I valori scelti localmente possono essere scartati in questa fase.

La scansione ha un costo esplicito di 45–102 patch con tutti i controlli disponibili. Le sue 13 o 15 configurazioni perturbate consumano il budget delle prove WB2. Il limite delle letture decisionali v2 dipende da candidati, livelli e passaggi. La ricerca riserva spazio per la riconferma e rispetta eventuali limiti espliciti più stretti. A luce fissa una soluzione al bordo della mappa può portare a una nuova mappa centrata sulla correzione confermata. La luce congiunta ±1 è disponibile nella prima mappa e resta poi bloccata. Una mappa riutilizzata richiede solo il controllo ottico iniziale di 3 o 6 patch, conteggiato nel budget decisionale.

Il report HTML e `adio-joint.json` mostrano sorgente della mappa, configurazioni, previsioni, misure, esiti e ragione di un eventuale ritorno a v1.2. Le variazioni sono relative al centro di ogni mappa. Senza ciclo in nit, `Earlier` contiene i passaggi precedenti. `StopReason` indica la causa di arresto locale e `Fallback` segnala v1.2. `Selected` indica la selezione locale. Per conoscere l'esito sulla TV consulta lo stato finale del report e la verifica di ripristino. `Profile.Restored` riguarda soltanto la mappatura separata. In caso di riuso gli identificatori delle letture nel profilo si riferiscono alla sessione originale.

## Target SDR in nit

In SDR Relative Y il motore ADIO v2 offre tre obiettivi in nit. Il controllo dedicato della luce è incluso in queste tre scelte. Prima di confermare la TV controlla la voce **luce ±6 tacche** nel piano.

- **Mantieni il bianco misurato** è la scelta iniziale. Il motore usa il bianco al 100% appena misurato dopo il backup. Lo congela per tutti i passaggi della sessione. Una misura precedente in Targets viene ignorata.
- **Imposta un valore** mostra il campo Bianco (nit). Il valore iniziale modificabile è 120 nit.
- **Intervallo** mostra Min e Max (inizialmente 110–130 nit). Se il bianco è nella fascia il motore lascia la luce invariata. Fuori fascia cerca il limite più vicino. L’avviso è misurato dal bordo superato. I tentativi sono valutati al rispettivo bianco entro i limiti. Prima della verifica una nuova misura al 100% determina il riferimento comune, limitato alla fascia. La serie iniziale viene ricalcolata con lo stesso riferimento, usando le repliche originali a parità di codici e sfondo. Il CSV conserva i valori al momento dell’acquisizione.

Il simulatore usa una variazione del 4% del bianco iniziale per tacca. Il driver Samsung usa il valore fisico letto dal backup e verifica ogni scrittura.

### Soglie iniziali modificabili

| Misura sulla verifica indipendente | Obiettivo | Limite per proporre un avviso |
|---|---:|---:|
| Bianco al 100% | Bianco iniziale o manuale ±2 nit, oppure intervallo | 5 nit oltre il riferimento o il bordo |
| ΔE00 medio dei grigi | ≤ 1 | ≤ 2 |
| ΔE00 massimo dei grigi | ≤ 2 | ≤ 3 |
| Errore medio assoluto EOTF dei grigi | ≤ 2% | ≤ 5% |

I valori sono sperimentali. Imposta il bianco desiderato entro l’intervallo della sonda prima dell’avvio. Nelle modalità misurata e manuale il target resta fisso nel calcolo di ΔE00 e Y durante l’intera calibrazione. La forma della curva viene verificata usando il bianco fisico di ciascuna serie e il nero di riferimento, eventualmente rimisurato se richiesto. Una variazione intenzionale del bianco rispetto alla partenza può quindi essere accettata.

### Sequenza e limiti

1. Il motore conserva un unico backup iniziale, misura gli ancoraggi e la serie di controllo indipendente. Porta il bianco verso il target una tacca per volta, entro i limiti del driver e al massimo sei tacche in entrambe le direzioni rispetto al backup. Misura il bianco a ogni passo. Si ferma entro la tolleranza, al superamento del target o al primo passo senza miglioramento. In quest’ultimo caso torna alla tacca precedente.
2. Esegue EOTF se selezionato. Per ogni passaggio WB2 acquisisce una nuova mappa RGB di 45 patch, oppure 90 con i livelli aggiuntivi. Durante la ricerca confronta i grigi normalizzati al bianco della prova. Permette una variazione temporanea del bianco fino al 15% rispetto all’inizio del passaggio. Le verifiche della previsione usano XYZ fisico. Se la mappa è inattendibile torna al centro del passaggio prima di valutare rifinitura o ripiego.
3. Rimisura la regolazione RGB scelta, recupera il bianco con la luce e ricontrolla i livelli della mappa. Una variazione oltre 0,75 m-u′v′ o 1,5% di Y normalizzata fa ripetere la caratterizzazione se rimangono tempo e prove. Se attivo, anche lo stadio EOTF può ripartire. Il motore può affinare ulteriormente un risultato ancora lontano dagli obiettivi.
4. Tra le configurazioni locali misurate privilegia quelle entro gli obiettivi, poi quelle entro i limiti di avviso. A parità di fascia usa il ΔE00 RMS sulla griglia, con margine di 0,05. Se deve tornare a un passaggio precedente, ripristina i suoi valori di luce, WB2, gamma e ombre e li rimisura. Il WB20 opzionale segue questa scelta. Se è previsto anche il CMS ADIO v2, la regolazione della luce termina prima della mappa CMS. La serie indipendente resta esclusa dall’ottimizzazione.
5. Il motore verifica la candidata e, prima di mantenerla, ripete la serie indipendente e il bianco. Restano attive le verifiche di miglioramento dei grigi, non regressione dei colori, Y ed EOTF. Sul limite di regressione Y si aggiunge il solo scostamento percentuale del bianco misurato entro la tolleranza. La guardia di forma EOTF rimane attiva anche se il bianco è perfetto.

La ricerca consente da 1 a 5 passaggi e da 1 a 180 minuti (valori iniziali 3 e 90). Il limite globale delle prove può ridurre i passaggi. Il tempo è controllato tra le operazioni, dalla prima regolazione della luce fino alla fine degli stadi. Backup, misure iniziali, verifica indipendente finale e ripristino sono esclusi. Un timeout causa il ripristino, come un errore di comunicazione o un’interruzione.

**Chiedi sui compromessi** consente la conferma manuale solo entro i limiti di avviso e con due serie complete. Sono inoltre necessari il superamento delle guardie sui grigi, sui colori e sulla forma EOTF, un ΔE00 RMS complessivo migliore, colori senza aumento di RMS e regressione Y entro 2 punti percentuali più lo scarto percentuale del bianco dal target. La conferma è facoltativa e viene registrata separatamente. Se manca o se una misura supera i limiti il motore ripristina il backup. In Dry-Run verifica la candidata, ripristina e misura lo stato ripristinato.

Nel report HTML consulta **Target SDR**. Il file `adio-nits.json` contiene le soglie, le mappe dei passaggi, le misure per tacca, le decisioni e l’esito. `CurrentLight` indica l’ultima tacca di ricerca prima dell’eventuale ripristino. `Accepted` e `Restored` descrivono l’esito della sessione. `adio-joint.json` contiene l’ultimo tentativo WB2. Una selezione locale può essere respinta dalla verifica indipendente.

## AutoCal ADIO SDR

Le normali sessioni registrano in `wb2-samples.json` anche le misure valide delle prove scartate, le letture incrociate e W100. L'ordine dei sei registri è Gain R, G, B seguito da Offset R, G, B. `ReadingId` collega le repliche ai CSV. `candidate-verification.json` conserva la valutazione prima della conferma o del ripristino. La valutazione effettiva del motore resta in `domain-verification.json`.

**Chiedi sui compromessi** è facoltativo e disattivato all'avvio. Vale per ADIO WB2 SDR Relative Y con criteri predefiniti. Le guardie locali del solver restano attive. Nella verifica finale, un avviso fotometrico può arrivare all'operatore solo dopo una seconda serie con nuova misura del bianco. Servono verifiche complete, grigi migliorati oltre il margine di rumore, colori senza aumento di ΔE00 RMS e miglioramento complessivo per la serie che genera l'avviso. L'altra serie deve superare la verifica standard o rientrare anch'essa nella fascia di avviso.

I limiti sperimentali per chiedere una decisione sono |ΔW| ≤ 5%, peggioramento medio Y ≤ 2 punti percentuali ed EOTF ≤ 1,5 punti. Il messaggio mostra i risultati e gli errori per livello. **No** è la scelta predefinita e ripristina il backup. L'eventuale accettazione manuale è registrata separatamente e non trasforma in superata una verifica fallita. In dry-run il ripristino resta obbligatorio.

## Integrazione di altri display

Il modello `DisplayResponse` riceve controlli nominati con centro, intervallo, passo e operazione di modifica, più una funzione di misura. I driver hardware di AutoCal implementano `IVerifiedControlSession` per l'esclusione delle operazioni concorrenti, il backup e la certificazione. Il percorso WB2 corrente associa i primi sei controlli RGB del contratto D65Cal. `IPanelLightProbe` è opzionale e richiede una retroilluminazione con origine verificata e ripristino gestito dal driver. Per altri marchi serve un adattatore e il collegamento alla selezione dispositivo.

Per il ciclo con obiettivo in nit il driver deve implementare anche `ITargetPanelLight`, con origine verificata, controllo dei limiti e dei passi, rilettura e ripristino dalla stessa sessione. La disponibilità della sola sonda ±1 non abilita la ricerca estesa.
