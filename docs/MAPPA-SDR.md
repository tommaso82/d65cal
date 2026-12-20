# Mappa SDR e revisione delle misure

La mappa misura la risposta locale del display. Il modello predice XYZ a più livelli di grigio e verifica una combinazione di due controlli. La modalità sperimentale ADIO v2.1 usa questa mappa per scegliere una configurazione WB2 congiunta. ADIO v1.2 rimane disponibile separatamente.

## Prima prova

Apri **AutoCal** dalla barra inferiore. La pagina 7 mostra la destinazione scelta in **Meter**. Per una prova offline usa **Simulatore offline**. Per il televisore seleziona **Sonda ArgyllCMS + Pattern HDMI**, verifica sonda e correzione, poi associa il televisore e sblocca le scritture in **Display**. Con **Solo Pattern HDMI** o con il televisore bloccato l’avvio hardware è disabilitato.

Per testare il WB2 lascia **WB2 e luce**, **Mantieni il bianco misurato** e **Ripristina sempre (Dry-Run)** in SDR Relative Y. Controlla il riepilogo, poi premi **Avvia prova e ripristina**. La conferma per la TV mostra l’indirizzo, l’ingresso e la modalità letti al momento, il controllo del segnale e le regolazioni consentite. Anche la prova scrive temporaneamente sul televisore. Verifica sempre l’esito del ripristino.

| Profilo | Operazioni |
|---|---|
| WB2 e luce | Bilanciamento a due punti e gestione della luce secondo la scelta in Luminanza |
| Solo WB2 | Gain e Offset con luce fissa |
| ADIO 2.2 · WB2 sperimentale | Due mappe RGB con 0–4 passate intermedie a verde fisso, solo SDR Relative Y |
| Solo CMS | Verifica del neutro e regolazione dei sei colori, con luce e WB fissi |
| Solo luminosità | Obiettivo manuale o intervallo in SDR Relative Y. Mantiene fissi WB e CMS |
| Mappa gamma e ombre | Misura temporanea dei due controlli con ripristino obbligatorio |
| Mappa gamma + WB2 | Prima la mappa reversibile, poi il WB2 a luce fissa |
| WB2 + CMS · luce fissa | Regola il WB2 e poi i sei colori |
| WB2 + CMS e luce | Consente anche il controllo della luminanza prima del CMS |
| Rapida · WB2 v1.2 | ADIO v1.2 in SDR, senza mappa e senza controllo luce |
| Scala di grigi | Con ADIO 2.1 misura gamma e ombre, ripristina i due controlli e regola il WB2 con gestione luce |
| Completa | Scala di grigi seguita dal CMS. In ADIO 2.1 il WB20 resta escluso |
| Personalizzata | Scelta degli stadi. Il WB20 è disponibile come stadio classico separato |
| Mappa WB2 SDR | Misura la mappa RGB e ripristina il backup, con prova luce ±1 facoltativa sulla TV |

**Impostazioni avanzate** raccoglie motore, livelli della mappa, nero finale, soglie e limiti di ricerca. Appaiono solo i controlli applicabili. HDR10 usa il motore classico. In SDR con ADIO v2.1 la mappa estesa a sei livelli è preselezionata.

In **Al termine** scegli una delle quattro politiche.

- **Ripristina sempre (Dry-Run)** ripristina il backup dopo la prova.
- **Mantieni se conforme** conserva soltanto una soluzione accettata e riconfermata.
- **Chiedi sui compromessi** richiede una decisione nei soli casi di avviso ammessi con ADIO SDR Relative Y. Mantiene automaticamente i risultati conformi.
- **Chiedi sempre** richiede una decisione anche sui risultati conformi. Se è già stato confermato un compromesso non ripete la domanda. Un risultato respinto dalle verifiche obbligatorie viene ripristinato direttamente.

## Prova di ADIO 2.2 sul WB2

In **AutoCal** scegli **ADIO 2.2 · WB2 sperimentale**. Per la prima prova lascia **Iterazioni RB intermedie** su **2** e scegli **Ripristina sempre (Dry-Run)**. Per isolare il contributo di RB confronta una prova a 2 con una a 0 partendo dalle stesse regolazioni. Il numero scelto è un massimo. Il profilo lascia fissi retroilluminazione, gamma, ombre, WB20 e CMS.

1. ADIO acquisisce una nuova mappa RGB a 20, 30, 50, 80, 90 e 100%. Prova Gain e Offset fino a ±2 tacche nei limiti del display. Usa la ricerca congiunta della 2.1 con un massimo di 8 candidati e conferma il miglioramento.
2. Ogni passata RB riparte dall’ultimo centro misurato e usa le sensibilità della prima ricerca. Gain G e Offset G restano fermi. I quattro comandi R e B possono variare di una tacca in entrambe le direzioni. Uno solo può arrivare a due. ADIO simula fino a 296 mosse e misura la migliore previsione utile. Per avanzare serve una seconda lettura che confermi il vantaggio oltre il rumore. Se manca il vantaggio, ripristina il centro e chiude le passate RB.
3. Anche con 0 passate RB, ADIO acquisisce una seconda mappa completa fino a ±2. Ora il verde torna disponibile. La rifinitura ammette al massimo una tacca per controllo, fino a 728 combinazioni simulate. Un tentativo respinto lascia attiva la configurazione precedente per la verifica indipendente.

Il limite di ricerca è 120 minuti. Servono almeno 30 prove disponibili. La ricerca locale confronta le curve rispetto al bianco al 100% di ciascuna configurazione. La verifica indipendente conserva i riferimenti e i criteri di sicurezza ordinari. Durante RB e rifinitura gli scostamenti fotometrici locali vengono segnalati. Una mappa può essere usata con un solo livello fuori tolleranza Y tra 1,5% e 3%, se le verifiche cromatiche sono valide. Una previsione RB imprecisa resta segnalata e non aggiorna le sensibilità. Il passaggio successivo richiede comunque un miglioramento misurato e riconfermato.

Nel rapporto HTML controlla le configurazioni e gli esiti delle singole fasi. In `adio-2.2.json` trovi la fase finale, le precedenti in `Earlier`, le previsioni, le letture XYZ, i tempi e fino a tre alternative classificate per ogni fase RB e RGB finale. Un miglioramento locale può essere respinto dalla verifica indipendente. In Dry-Run verifica sempre il ripristino del backup.

## Quanto insistere con ADIO v2.1

In **AutoCal → Impostazioni avanzate → Ricerca ADIO v2.1** scegli quanto tempo dedicare alla ricerca. Il profilo **Rapida · WB2 v1.2** nel menu principale continua a selezionare v1.2. La profondità **Rapida** in questa sezione mantiene il motore v2.1.

| Ricerca | Candidati per mappa | Passaggi WB2 | Passaggi CMS | Rifiniture | Minuti ricerca |
|---|---:|---:|---:|---:|---:|
| Rapida | 3 | 1 | 1 | 0 | 30 |
| Bilanciata (iniziale) | 8 | 3 | 3 | 1 | 90 |
| Approfondita | 20 | 5 | 5 | 3 | 180 |

Sono limiti massimi sperimentali. Puoi cambiare un singolo campo e passare a **Personalizzata**. Valori ammessi in ordine di tabella, 1–20, 1–5, 1–5, 0–3, 1–180. Il riepilogo prima dell’avvio mostra i limiti effettivi. Le condizioni di misura sul televisore determinano la durata reale.

- **Candidati per mappa** limita le proposte congiunte misurate per ciascuna mappa WB2 e per ciascun colore in ogni passaggio CMS. Le misure della mappa e le conferme sono conteggiate a parte. La ricerca scarta i candidati già provati nella stessa mappa, aggiorna le pendenze XYZ con una secante smorzata e si ferma dopo due tentativi consecutivi senza un miglioramento significativo, quando non vede ulteriori mosse utili o quando raggiunge il target.
- **Passaggi** limita le ricentrature successive a una correzione utile. In CMS ogni passaggio ricontrolla tutti i colori. Se un colore è già a posto, il motore può evitarne la nuova caratterizzazione.
- **Rifiniture** limita le ripartenze a passo ridotto dopo un passaggio inconcludente. Occorre un passaggio disponibile. Nel CMS il valore zero disattiva anche la seconda misura di una pendenza debole o curva a passo diverso.
- **Minuti ricerca** vale anche a luce fissa. Scaduto il tempo si ripristina il backup. **Max prove Auto** in Targets rimane il tetto globale. Se le prove residue sono insufficienti, il motore può fermarsi prima e portare la migliore configurazione disponibile alla verifica. I limiti dei profili non aumentano automaticamente Max prove Auto.

Il report indica obiettivo raggiunto, assenza di mosse utili, rumore, stagnazione, limiti di ricerca o modello inattendibile. Il raggiungimento dell’obiettivo locale va sempre verificato sulla serie indipendente.

## WB2 + CMS in SDR con ADIO v2.1

Per la prima prova scegli **WB2 + CMS e luce**, **Mantieni il bianco misurato** e **Ripristina sempre (Dry-Run)**. In **Impostazioni avanzate** usa **ADIO v2.1 · congiunto**. Puoi provare un solo passaggio WB2 per misurare il costo della sessione. Il limite **Passaggi WB2** riguarda solo il bianco. Lascia **Max prove Auto** a 180 in Targets. La soglia minima per questo percorso è 72, di cui 42 riservate al primo passaggio CMS. Una prova indica una configurazione, che può comportare più scritture e letture.

Anche **Solo CMS** consente la ricerca ADIO. Se scegli il motore classico, v1.2 per il WB2 oppure HDR10, il CMS resta classico. Con ADIO 2.1 servono almeno 42 prove per il solo CMS, 72 con WB2 e 77 con WB2 e mappa gamma. La verifica del neutro viene eseguita anche entrando direttamente dal CMS.

### Sequenza e motivi di arresto

1. La sessione conserva i valori presenti nel backup. Controlla prima eventuali divergenze da una prova precedente. Nessun azzeramento automatico. Terminate le regolazioni di bianco e luce, il motore misura 30%, 80% e 100%. Se al 30/80% il ΔE00 medio o massimo supera le soglie di avviso, oppure il bianco supera l’avviso in nit quando attivo, interrompe e ripristina. Senza target in nit usa 2 e 3 per media e massimo.
2. Il motore attiva il CMS, ricontrolla i tre grigi e tiene fissi WB e luce. Una deriva superiore a 0,75 millesimi in u′v′ o 1,5% di Y su un livello all’attivazione porta al ripristino. Queste soglie sperimentali vanno verificate sul pannello.
3. Per ciascun colore RGBCMY oltre ΔE00 1 al 75% di stimolo e 75% di saturazione, prova i tre comandi RGB a ±2 tacche entro i limiti del dispositivo. Dalle differenze XYZ stima una Jacobiana locale 3×3. Cerca insieme i tre valori interi, misura la proposta e la mantiene localmente solo se il vantaggio supera il rumore e 0,05 ΔE00.
4. Le sonde misurate concorrono alla scelta insieme alle combinazioni proposte dal modello. Una previsione errata di oltre il maggiore tra 1 ΔE00 e tre volte il margine di misura blocca l’aggiornamento della pendenza. Il motore può ancora usare il risultato reale, cercare a una tacca di distanza e riconfermare la scelta. Verifica tutti e sei i colori e tre grigi dopo ogni passaggio. Se perde il vantaggio o peggiora troppo un altro colore, recupera e ricontrolla l’ultimo stato valido. Il confronto include l’effetto dell’attivazione della modalità CMS. Se il beneficio complessivo manca, il motore torna allo stato precedente al CMS. Il WB2 può restare solo se supera le verifiche indipendenti. **Solo CMS** richiede un guadagno confermato sui colori.
5. Le serie indipendenti contano 37 patch ciascuna, con sette grigi, sei colori al 56% di saturazione e 24 ColorChecker. Restano escluse dall’ottimizzazione. Una regressione di RMS o massimo oltre la tolleranza in uno dei due gruppi cromatici blocca il mantenimento. Restano in vigore i controlli su grigi, bianco ed EOTF. La soglia locale di 1 sui sei colori è un criterio di arresto della ricerca. I controlli indipendenti misurano la regressione rispetto alla partenza.

### Come leggere il collaudo

Le misure aggiuntive allungano la sessione. **Minuti ricerca** include il CMS nel ciclo in nit ed esclude le serie indipendenti e il ripristino. In Dry-Run confronta **Prima** con **Candidata** per giudicare la correzione. **Finale** segue il ripristino. Controlla sempre `FullCertified` in `restore-verification.json` sulla TV prima di riprovare.

In `report.html` cerca **ADIO v2.1 · CMS**. In `adio-cms.json` le voci `Limits`, `StopReason` e `Fits[].Attempts` documentano limiti, motivi e singoli tentativi. Trovi i registri iniziali, le pendenze XYZ, gli ID delle letture, le previsioni, i valori misurati e i motivi delle decisioni. `Fits[].Selected` indica una scelta locale. `SelectedPass` indica il passaggio confermato sulla griglia di lavoro, con 0 per il centro iniziale. `Accepted` e `Restored` descrivono l’esito della sessione. Conserva l’intera cartella della prova.

## Caratterizzazione separata

Scegli **Mappa WB2 SDR**, controlla i livelli in **Impostazioni avanzate** e premi **Misura e ripristina**. Questa procedura è facoltativa.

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

## AutoCal con ADIO v2.1

Per la ricerca congiunta senza target in nit seleziona **ADIO v2.1 · congiunto** nelle impostazioni avanzate e scegli **Lascia fissa la luce** oppure **Luce congiunta ±1** su hardware reale. Per l’ottimizzazione iterativa con controllo in nit vedi [Target SDR in nit](#target-sdr-in-nit).

Il comando di mappatura separata è facoltativo. Con ADIO v2.1 il motore acquisisce la risposta nella fase WB2, dopo eventuali regolazioni EOTF. Può riutilizzare l'ultima mappa separata completata e ripristinata nella stessa istanza dell'app se corrispondono identità del backup, contesto, impostazioni di acquisizione, livelli, registri e passi. Una nuova misura di tutti i livelli controlla la deriva prima del riuso. Una variazione di EOTF o delle altre regolazioni rispetto al backup impedisce il riuso. Alla chiusura dell'app la cache viene persa. I file JSON sono diagnostici.

### Scelta e conferma

1. Il motore controlla la deriva al ritorno e l'errore della prova combinata. I limiti sperimentali sono 1,5 m-u′v′ e 1,5% di Y a ogni livello. Se la verifica fallisce, il motore può rimappare a ±1 se rimangono passaggi e prove. Una previsione errata su una candidata restringe la rimappatura ai comandi coinvolti e alla coppia di controllo Gain B e Offset B.
2. Enumera le regolazioni entro i passi caratterizzati. Con tutti i sei registri RGB a ±2 e la retroilluminazione a ±1 ci sono 46.875 configurazioni incluso il centro. Le previsioni devono migliorare sia il ΔE00 RMS sia la distanza RMS da D65 in u′v′ e rispettare le guardie fotometriche. Il punteggio è la radice della media di ΔE00² + 0,25 × (1000 Δu′v′)². In previsione si aggiungono una penalità per l'incertezza e una per il numero di controlli modificati.
3. Confronta XYZ misurato e previsto. Un errore superiore a 2 millesimi in u′v′ o al 2% in Y rende inaffidabile la previsione. La misura resta candidata se migliora realmente e rispetta i vincoli. Il modello si aggiorna solo con previsioni attendibili.
4. Confronta le configurazioni osservate nella mappa corrente e le proposte successive. Può esplorare mosse vicine alla migliore misura quando il modello esaurisce le proposte utili. Rimisura la vincitrice su tutta la griglia. Se la conferma fallisce, torna al centro. Con tempo e prove disponibili riparte da una correzione confermata anche interna alla mappa. ADIO v1.2 resta selezionabile a mano. Errori di comunicazione, misure invalide e cancellazione attivano il recupero.
5. Il motore completa gli eventuali altri stadi selezionati. Le due serie di verifica indipendenti e il nuovo controllo del bianco rimangono decisivi. I valori scelti localmente possono essere scartati in questa fase.

La mappa WB2 di AutoCal richiede fino a 45 patch di base o 96 estese, compreso il controllo intermedio di deriva nella seconda. L’opzione luce congiunta ±1 aggiunge due scansioni alla prima mappa. In combinazione con CMS si aggiungono misure a 75/75 sul rosso nella base e su RGB nell’estesa, rispettivamente 14 e 42 patch con i soli sei registri WB2. Le sensibilità colore contribuiscono a ordinare proposte WB2 di qualità simile. La ricerca rimane locale e per stadi. Le interazioni fra i sei colori si verificano a ogni passaggio CMS. Il motore esclude il riuso della mappa separata nei percorsi con target in nit o CMS congiunto.

Il report HTML e `adio-joint.json` mostrano sorgente della mappa, configurazioni, previsioni e misure. Le variazioni sono relative al centro di ogni mappa. Senza ciclo in nit, `Earlier` contiene i passaggi precedenti. `Winner` identifica la provenienza della scelta locale, `StopReason` il motivo di arresto. In caso di riuso gli identificatori nella mappa si riferiscono alla sessione originale.

## Gamma e ombre in ADIO 2.1

Sul Samsung SDR i due registri sono `gamma.BT1886` e `brightness`. La retroilluminazione ha il proprio comando `backlight`. La mappa usa ±1 tacca nei limiti disponibili e una prova combinata se entrambi gli assi sono accessibili. Misura 10, 20, 30, 50, 80, 90 e 100%, aggiungendo il 5% se il riferimento e la luminanza prevista lo consentono. Con entrambi gli assi servono 49 o 56 patch. Il motore controlla il rientro dei registri e della risposta ottica prima di proseguire. In ADIO 2.1 queste misure sono sperimentali e i due registri tornano ai valori di partenza anche in **Completa**. Il motore classico offre la regolazione persistente.

## Recupero e lettura dei risultati

In AutoCal su TV Samsung, un’interruzione può lasciare uno stato diverso dal backup della stessa TV, ingresso e modalità. Alla riapertura di AutoCal verifica le differenze elencate. **No** annulla l’avvio e indica il file per **Ripristina Backup**. **Sì** accetta lo stato attuale come nuova base. Il controllo dipende dalla disponibilità dell’archivio locale.

Conserva la cartella intera, in particolare `adio-session.json`. In `Samples` trovi stato e XYZ durante la ricerca, in `Effects` le differenze per tacca fra letture compatibili, in `Tone` la mappa gamma e in `Checks` gli avvisi sulle verifiche. Le misure indipendenti restano escluse dall’apprendimento. I tempi di attesa su hardware possono aumentare fino a 1,5 s oltre il ritardo impostato sulle transizioni e nelle ombre.

Per ciascuna patch di verifica, un aumento ΔE00 oltre il maggiore fra 0,20 e due volte il rumore combinato genera un avviso. Oltre il maggiore fra 0,50 e tre volte il rumore blocca il mantenimento. Per i sei colori di verifica gli obiettivi sperimentali di media e massimo sono 1,5 e 3, con limiti di avviso 2,5 e 4. Per il WB2 senza obiettivo in nit sono 1 e 2, con limiti 2 e 3. Gli avvisi richiedono le altre verifiche e una scelta esplicita per mantenere la calibrazione.

## Target SDR in nit

In SDR Relative Y il motore ADIO v2.1 offre tre obiettivi in nit. Il controllo dedicato della luce è incluso in queste tre scelte. Prima di confermare la TV controlla la voce **luce ±6 tacche** nel piano.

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
2. Esegue la mappa reversibile gamma e ombre se richiesta. Per ogni passaggio WB2 acquisisce una nuova mappa RGB. Confronta i grigi normalizzati al bianco della prova. Permette una variazione temporanea del bianco fino al 15% rispetto all’inizio del passaggio. Le verifiche della previsione usano XYZ fisico.
3. Rimisura la regolazione RGB scelta, recupera il bianco con la luce e ricontrolla i livelli della mappa. Una variazione oltre 0,75 m-u′v′ o 1,5% di Y normalizzata fa ripetere la caratterizzazione se rimangono tempo e prove. Il motore può affinare ulteriormente un risultato ancora lontano dagli obiettivi.
4. Tra le configurazioni locali misurate privilegia quelle entro gli obiettivi, poi quelle entro i limiti di avviso. A parità di fascia usa il ΔE00 RMS sulla griglia, con margine di 0,05. Se deve tornare a un passaggio precedente, ripristina i suoi valori di luce, WB2, gamma e ombre e li rimisura. Il WB20 opzionale segue questa scelta. Se è previsto anche il CMS ADIO v2.1, la regolazione della luce termina prima della mappa CMS. La serie indipendente resta esclusa dall’ottimizzazione.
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
