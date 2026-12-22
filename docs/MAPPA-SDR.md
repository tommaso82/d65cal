# Mappa SDR e revisione delle misure

In SDR, AutoCal usa ADIO 2.2 per il bilanciamento a due punti e il CMS. La retroilluminazione rimane fissa in tutti e tre i percorsi principali.

## Prima prova

Apri **AutoCal** dalla barra inferiore. La pagina 7 mostra la destinazione scelta in **Meter**. Per una prova offline usa **Simulatore offline**. Per il televisore seleziona **Sonda ArgyllCMS + Pattern HDMI**, verifica sonda e correzione, poi associa il televisore e sblocca le scritture in **Display**. Con **Solo Pattern HDMI** o con il televisore bloccato l’avvio hardware è disabilitato.

Per testare il WB2 lascia **Solo WB2** e **Ripristina (Dry-Run)** in SDR Relative Y. Controlla il riepilogo, poi premi **Avvia prova e ripristina**. La conferma per la TV mostra l’indirizzo, l’ingresso e la modalità letti al momento, il controllo del segnale e le regolazioni consentite. Anche la prova scrive temporaneamente sul televisore. Verifica sempre l’esito del ripristino.

| Workflow | Operazioni in SDR |
|---|---|
| Solo WB2 | Regola Gain e Offset RGB in Relative Y. |
| Solo CMS | Regola i sei colori mantenendo il bilanciamento attuale. |
| WB2 + CMS | Regola il bianco in Relative Y, poi passa ai colori. |

Attiva **Strumenti separati** per scegliere **Solo luminosità**, **Mappa WB2 SDR**, **Mappa gamma e ombre** o **WB20**. Cambiando strumento si torna al Dry-Run. Entrambe le mappe diagnostiche richiedono il ripristino. La mappa WB2 separata serve ad analizzare il display. Ogni calibrazione WB2 esegue le proprie mappe.

In HDR10 il programma usa automaticamente il percorso classico. In **Impostazioni avanzate** puoi aggiungere gamma e ombre prima del WB2 o WB20 dopo il WB2. Il CMS resta l’ultimo stadio di regolazione. Tra gli strumenti separati rimane disponibile WB20.

In **Al termine** scegli come gestire il risultato.

- **Ripristina (Dry-Run)** riporta il TV allo stato di partenza.
- **Mantieni se conforme** conserva le regolazioni accettate e riconfermate.
- **Chiedi conferma** richiede una decisione anche sui risultati conformi. Se confermi un avviso ammesso, non compare una seconda domanda. Un veto bloccante non può essere superato con la conferma.

## Prova di ADIO 2.2 sul WB2

In **AutoCal** scegli **Solo WB2**. Per la prima prova lascia **Iterazioni RB** su **2** e scegli **Ripristina (Dry-Run)**. Per isolare il contributo di RB confronta una prova a 2 con una a 0 partendo dalle stesse regolazioni. Il numero scelto è un massimo. Il profilo lascia fissi retroilluminazione, gamma, ombre, WB20 e CMS.

1. ADIO acquisisce una nuova mappa RGB a 20, 30, 50, 80, 90 e 100%. Prova Gain e Offset fino a ±2 tacche nei limiti del display. La ricerca congiunta valuta fino a 8 candidati per impostazione iniziale e conferma il miglioramento.
2. Ogni passata RB riparte dall’ultimo centro misurato e usa le sensibilità della prima ricerca. Gain G e Offset G restano fermi. I quattro comandi R e B possono variare di una tacca in entrambe le direzioni. Uno solo può arrivare a due. Se la prima mappa segnala curvatura anche a un solo livello, quel controllo resta limitato a una tacca nelle passate RB. ADIO simula fino a 296 mosse e misura la migliore previsione utile. Per avanzare serve una seconda lettura che confermi il vantaggio oltre il rumore. Se manca il vantaggio, ripristina il centro e chiude le passate RB.
3. Anche con 0 passate RB, ADIO acquisisce una seconda mappa completa fino a ±2. Ora il verde torna disponibile. La rifinitura ammette al massimo una tacca per controllo, fino a 728 combinazioni simulate. Un tentativo respinto lascia attiva la configurazione precedente per la verifica indipendente.

Il limite iniziale di ricerca è 120 minuti. Servono almeno 30 prove disponibili. La ricerca locale confronta le curve rispetto al bianco al 100% di ciascuna configurazione. La verifica indipendente conserva i riferimenti e i criteri di sicurezza ordinari. Durante RB e rifinitura gli scostamenti fotometrici locali vengono segnalati. Una mappa può essere usata con un solo livello fuori tolleranza Y tra 1,5% e 3%, se le verifiche cromatiche sono valide. Una previsione RB imprecisa resta segnalata e non aggiorna le sensibilità. Il passaggio successivo richiede comunque un miglioramento misurato e riconfermato.

Nel rapporto HTML controlla le configurazioni e gli esiti delle singole fasi. In `adio-2.2.json` trovi la fase finale, le precedenti in `Earlier`, le previsioni, le letture XYZ, i tempi e fino a tre alternative classificate per ogni fase RB e RGB finale. Un miglioramento locale può essere respinto dalla verifica indipendente. In Dry-Run verifica sempre il ripristino del backup.

## Limiti in Impostazioni avanzate

| Parametro | Valore iniziale | Intervallo |
|---|---:|---:|
| Iterazioni RB | 2 | 0–4 |
| Candidati per mappa | 8 | 1–20 |
| Passaggi CMS | 3 | 1–5 |
| Rifiniture CMS | 1 | 0–3 |
| Minuti di ricerca | 120 per Solo WB2, 90 per CMS, combinato e luminosità | 1–180 |

Sono limiti massimi. La verifica indipendente e il ripristino restano fuori dal tempo di ricerca. Per il nero finale puoi richiedere una nuova misura quando usi SDR Relative Y senza nero manuale.

## CMS 2.2 in SDR

In **AutoCal** scegli **Solo CMS** oppure **WB2 + CMS**. Per la prima prova usa **Ripristina (Dry-Run)** e lascia **Max prove Auto** a 180 in Targets. La ricerca richiede almeno 42 prove per il solo CMS, 72 con WB2. Una prova può richiedere più comandi TV e più letture.

**WB2 + CMS** in SDR Relative Y esegue le due mappe WB2 2.2 con le passate RB intermedie, poi il CMS. Le misure CMS iniziano dopo la rifinitura del bianco.

### Ricerca

1. Il motore misura i grigi 30/80/100% e i sei colori prima di attivare Custom. Misura nuovamente il neutro e i colori in Custom. Durante il CMS lascia fissi i registri del bianco e la luce.
2. Per ogni colore con ΔE00 sopra 1 a stimolo e saturazione 75%, varia un comando RGB alla volta fra −3 e +3 e ritorna al centro. Su un canale debole prova ±5, su uno curvo restringe a ±2 e poi ±1. Si adatta ai fine corsa ed esclude le pendenze incerte. La prima ricerca è limitata a ±3 anche se una sonda è arrivata a ±5. Seguono ±2 e ±1.
3. Il motore confronta le combinazioni intere previste e le sonde misurate entro il raggio di ricerca. Aggiorna il modello solo se la previsione è attendibile. Se il vincitore è l’ultima proposta ancora applicata e la mappa è affidabile, passa alla verifica globale senza una lettura locale duplicata.
4. Dopo ogni passaggio ricontrolla sei colori e tre grigi. Conserva il miglioramento RMS oltre il rumore. Sui colori residui riusa le pendenze del passaggio accettato se il centro ottico e i registri dell’asse concordano, anche se sono cambiati altri assi CMS. Una previsione fallita può riaprire la mappa del solo colore coinvolto entro il budget.
5. Le serie indipendenti di 37 patch includono sette grigi, sei colori al 56% e 24 ColorChecker. Restano escluse dalla ricerca. In Dry-Run confronta **Prima** con **Candidata**. La serie **Finale** segue il ripristino.

### Impostazioni avanzate → CMS 2.2 · soglie e veto

Ogni regola dispone di una soglia e delle modalità **Disattivato**, **Avviso** e **Bloccante**. Per iniziare è bloccante solo il guadagno RMS colori, con soglia 0,05 ΔE00 e margine di rumore. Si applica al confronto fra i sei colori prima e dopo il CMS e all’insieme dei 30 colori delle verifiche indipendenti rispetto all’inizio della sessione. Grigi, luminanza, MAPE Y, EOTF, singoli colori e RMS ColorChecker generano avvisi. Sotto 1 ΔE00 l’oscillazione individuale è tollerata. Le patch fuori gamut, incluso CC 18 in Rec.709, rimangono nelle statistiche e hanno una regola individuale distinta.

**Rendi tutti i veto qualitativi CMS non bloccanti** converte i blocchi in avvisi. Può consentire di mantenere Custom anche senza un vantaggio misurabile. La ricerca continua a selezionare le mosse che migliorano il risultato. **Chiedi conferma** richiede la decisione dell’operatore sugli avvisi. Le verifiche tecniche e il ripristino certificato restano obbligatori.

Se il WB iniziale supera una soglia bloccante, il CMS viene saltato. Se Custom altera il neutro oltre un limite bloccante o il CMS viene respinto, il motore recupera registri e modalità precedenti e ricontrolla grigi e colori. In una catena può conservare il WB solo dopo le sue verifiche indipendenti. Errori di comunicazione, misure non valide e rientro non verificabile comportano il tentativo di ripristino integrale.

In **ADIO 2.2 · CMS** nel rapporto HTML e in `adio-cms.json` controlla `Policy`, `ProbeReads`, `ProbeWrites`, `Fits[].Reused`, `Fits[].DirectSelection` e `SelectedPass`. Le scritture di mappa contano regolazioni di registro, esclusi i selettori. `PreCmsRestored` indica CMS saltato o annullato. `Accepted` riguarda il CMS e `Restored` il ripristino integrale. Sulla TV controlla sempre `FullCertified` in `restore-verification.json` dopo un ripristino integrale. Validazione hardware ancora da eseguire.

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

## Mappa gamma e ombre

Sul Samsung SDR i due registri sono `gamma.BT1886` e `brightness`. La retroilluminazione ha il proprio comando `backlight`. La mappa usa ±1 tacca nei limiti disponibili e una prova combinata se entrambi gli assi sono accessibili. Misura 10, 20, 30, 50, 80, 90 e 100%, aggiungendo il 5% se il riferimento e la luminanza prevista lo consentono. Con entrambi gli assi servono 49 o 56 patch. Il motore controlla il rientro dei registri e della risposta ottica prima di proseguire. La mappa termina con il ripristino.

## Recupero e lettura dei risultati

In AutoCal su TV Samsung, un’interruzione può lasciare uno stato diverso dal backup della stessa TV, ingresso e modalità. Alla riapertura di AutoCal verifica le differenze elencate. **No** annulla l’avvio e indica il file per **Ripristina Backup**. **Sì** accetta lo stato attuale come nuova base. Il controllo dipende dalla disponibilità dell’archivio locale.

Conserva la cartella intera, in particolare `adio-session.json`. In `Samples` trovi stato e XYZ durante la ricerca, in `Effects` le differenze per tacca fra letture compatibili, in `Tone` la mappa gamma e in `Checks` gli avvisi sulle verifiche. Le misure indipendenti restano escluse dall’apprendimento. I tempi di attesa su hardware possono aumentare fino a 1,5 s oltre il ritardo impostato sulle transizioni e nelle ombre.

### Verifica del WB2 a luce fissa in ADIO 2.2

In **Mantieni se conforme** un avviso consente di conservare il risultato dopo la seconda verifica. **Chiedi conferma** chiede una sola decisione dopo le verifiche. Un limite superato impone il ripristino in tutte le modalità. In Dry-Run la TV viene sempre ripristinata.

| Misura indipendente | Avviso | Ripristino |
|---|---|---|
| Variazione assoluta di W100 rispetto al bianco iniziale | oltre 2% | oltre 5% |
| Aumento dell’errore medio assoluto Y fisico | oltre 0,5 punti percentuali | oltre 2 punti |
| Aumento dell’errore medio assoluto EOTF | oltre 0,5 punti percentuali | oltre 1,5 punti |
| Grigi, ΔE00 medio o massimo | media oltre 2 o massimo oltre 3 | valgono anche le verifiche di regressione |
| Aumento ΔE00 di una patch | oltre 0,50 e oltre 3 volte il rumore combinato | oltre 2 e oltre 3 volte il rumore combinato |

Le due verifiche devono confermare il miglioramento dei grigi e la tenuta dei colori. Un aumento del ΔE00 RMS complessivo oltre il maggiore tra 0,05 e il rumore combinato RMS blocca il mantenimento. Restano obbligatori i controlli su completezza delle misure, segnale, LUT e stato della TV. Per le verifiche di CMS 2.2 valgono le soglie dedicate descritte sopra. Gli avvisi compaiono nel rapporto e nel campo `warnings` dei file di verifica, separati dai motivi di ripristino.

Per **Solo luminosità** restano le regole precedenti. Su ogni patch un aumento ΔE00 oltre il maggiore tra 0,20 e due volte il rumore combinato genera un avviso, oltre il maggiore tra 0,50 e tre volte il rumore blocca il mantenimento. Gli avvisi richiedono le altre verifiche e una scelta esplicita.

## Target SDR in nit

In SDR Relative Y apri **Strumenti separati** e scegli **Solo luminosità**. Il motore mantiene fissi WB e CMS. Prima di confermare la TV controlla la voce **luce ±6 tacche** nel piano.

- **Imposta un valore** mostra il campo Bianco (nit). Il valore iniziale modificabile è 120 nit.
- **Intervallo** mostra Min e Max (inizialmente 110–130 nit). Se il bianco è nella fascia il motore lascia la luce invariata. Fuori fascia cerca il limite più vicino. L’avviso è misurato dal bordo superato. I tentativi sono valutati al rispettivo bianco entro i limiti. Prima della verifica una nuova misura al 100% determina il riferimento comune, limitato alla fascia. La serie iniziale viene ricalcolata con lo stesso riferimento, usando le repliche originali a parità di codici e sfondo. Il CSV conserva i valori al momento dell’acquisizione.

Il simulatore usa una variazione del 4% del bianco iniziale per tacca. Il driver Samsung usa il valore fisico letto dal backup e verifica ogni scrittura.

### Soglie iniziali modificabili

| Misura sulla verifica indipendente | Obiettivo | Limite per proporre un avviso |
|---|---:|---:|
| Bianco al 100% | Bianco manuale ±2 nit, oppure intervallo | 5 nit oltre il riferimento o il bordo |
| ΔE00 medio dei grigi | ≤ 1 | ≤ 2 |
| ΔE00 massimo dei grigi | ≤ 2 | ≤ 3 |
| Errore medio assoluto EOTF dei grigi | ≤ 2% | ≤ 5% |

I valori sono sperimentali. Imposta il bianco desiderato entro l’intervallo della sonda prima dell’avvio. Nella modalità manuale il target resta fisso nel calcolo di ΔE00 e Y durante l’intera calibrazione. La forma della curva viene verificata usando il bianco fisico di ciascuna serie e il nero di riferimento, eventualmente rimisurato se richiesto. Una variazione intenzionale del bianco rispetto alla partenza può quindi essere accettata.

### Sequenza e limiti

1. Il motore conserva un unico backup iniziale, misura gli ancoraggi e la serie di controllo indipendente. Porta il bianco verso il target una tacca per volta, entro i limiti del driver e al massimo sei tacche in entrambe le direzioni rispetto al backup. Misura il bianco a ogni passo. Si ferma entro la tolleranza, al superamento del target o al primo passo senza miglioramento. In quest’ultimo caso torna alla tacca precedente.
2. Rimisura il bianco e verifica la serie indipendente prima di mantenere il risultato. Una variazione di luminosità richiesta dall’operatore viene valutata rispetto all’obiettivo in nit. La forma della curva viene verificata separatamente.

**Chiedi conferma** consente la conferma manuale solo entro i limiti di avviso e con due serie complete. Sono inoltre necessari il superamento delle guardie sui grigi, sui colori e sulla forma EOTF, un ΔE00 RMS complessivo migliore, colori senza aumento di RMS e regressione Y entro 2 punti percentuali più lo scarto percentuale del bianco dal target. La conferma è facoltativa e viene registrata separatamente. Se manca o se una misura supera i limiti il motore ripristina il backup. In Dry-Run verifica la candidata, ripristina e misura lo stato ripristinato.

Nel report HTML consulta **Target SDR**. Il file `adio-nits.json` contiene le soglie, le misure per tacca, le decisioni e l’esito. `CurrentLight` indica l’ultima tacca di ricerca prima dell’eventuale ripristino. `Accepted` e `Restored` descrivono l’esito della sessione. Una selezione locale può essere respinta dalla verifica indipendente.

## Integrazione di altri display

Il modello `DisplayResponse` riceve controlli nominati con centro, intervallo, passo e operazione di modifica, più una funzione di misura. I driver hardware di AutoCal implementano `IVerifiedControlSession` per l'esclusione delle operazioni concorrenti, il backup e la certificazione. Il percorso WB2 corrente associa i primi sei controlli RGB del contratto D65Cal. `IPanelLightProbe` è opzionale e richiede una retroilluminazione con origine verificata e ripristino gestito dal driver. Per altri marchi serve un adattatore e il collegamento alla selezione dispositivo.

Per il ciclo con obiettivo in nit il driver deve implementare anche `ITargetPanelLight`, con origine verificata, controllo dei limiti e dei passi, rilettura e ripristino dalla stessa sessione. La disponibilità della sola sonda ±1 non abilita la ricerca estesa.
