# FindAndFile

**Trovi qualsiasi file del PC mentre scrivi, poi lo copi, sposti, rinomini o elimini senza cambiare finestra.** Un file manager a due pannelli per Windows, in italiano e in inglese.

[Read in English](README.md)

![FindAndFile con due cartelle affiancate](images/it.png)

## Scaricare

**[Scarica FindAndFile-Setup.exe](https://github.com/SomebooksIT/FindAndFile/releases/latest/download/FindAndFile-Setup.exe)** (57 MB, gratuito) per Windows 10 versione 2004 o successiva, a 64 bit.

1. Apri il file. Non ha una firma digitale, quindi Windows può dire che "ha protetto il PC". Scegli **Ulteriori informazioni**, poi **Esegui comunque**. Se è attivo "Controllo intelligente delle app", Windows può bloccarlo senza lasciarti proseguire.
2. Lascia la spunta su **Everything**, a meno che tu non lo usi già. È il programma gratuito di voidtools che rende istantanee le ricerche. Windows chiede il permesso solo per questa parte.
3. FindAndFile si apre con una guida di quattro punti. Per rivederla premi `F1`.

Per aggiornare, scegli **Aggiorna** quando FindAndFile ti avvisa di una versione nuova, oppure apri il nuovo file di installazione sopra il vecchio: schede e impostazioni restano. La versione 1.0.0 non ha questo avviso: va aggiornata a mano, una volta sola. Per disinstallare usa "App installate" nelle Impostazioni di Windows. Everything si toglie a parte, perché può servire ad altri programmi.

## Che cosa fa

- **Cerca per nome** in tutto il PC, con i risultati mentre scrivi.
- **Cerca dentro i file:** quelli di testo, più i PDF e i documenti Office indicizzati da Windows.
- **Due pannelli e schede:** da una parte la cartella da cui prendi, dall'altra quella in cui metti.
- **Annulla** per copia, spostamento, rinomina ed eliminazione.
- **Anteprima** di Word, Excel, PowerPoint, PDF, immagini e testo con la barra spaziatrice, senza aprirli.
- **File più grandi** e **peso delle cartelle**, per vedere che cosa occupa spazio.
- **Dischi** mostra in una finestra a parte quanto è pieno ogni disco, il suo stato di salute e un grafico delle cartelle più pesanti.
- **Fai pulizia** divide una cartella in gruppi: programmi, archivi, file vecchi e copie identiche. Di ogni copia un file resta sempre fuori dall'elenco. FindAndFile non elimina mai nulla da solo.
- **Che cos'è questo file?** Tasto destro su un file che non riconosci, per sapere a che cosa serve, di quale programma è, chi lo ha fatto e quanto è certa la risposta.
- **Rispetta OneDrive:** non scarica i file solo online per mostrarli o cercarli, e chiede conferma prima di eliminarli.

FindAndFile non raccoglie dati. Si collega solo a GitHub, circa una volta al giorno, per sapere se c'è una versione nuova, e non invia nulla su di te o sui tuoi file. Il controllo si spegne nella guida (`F1`). "Cerca online", in "Che cos'è questo file?", apre il browser solo quando lo premi: VirusTotal riceve l'impronta di un programma, mai il file; per gli altri file una ricerca sul web riceve il nome. Schede e preferiti restano in `%LOCALAPPDATA%\FindAndFile`.

## Da sapere

- Chiudere la finestra la nasconde, così `Ctrl+Alt+F` la riapre subito. Per uscire davvero, tasto destro sull'icona vicino all'orologio.
- Il trascinamento funziona come in Esplora file: sullo stesso disco sposta, su un altro copia. `Ctrl` copia sempre, `Maiusc` sposta sempre.
- "Elimina" usa il cestino. Quando non è possibile, per esempio su una chiavetta, FindAndFile chiede prima.
- Senza Everything 1.4 acceso, la ricerca per nome copre solo la cartella aperta; mancano anche il peso delle cartelle, il grafico delle cartelle in "Dischi" e "File più grandi".

## Tasti

| Tasto | Azione |
|---|---|
| `Ctrl+Alt+F` | Richiama FindAndFile da qualunque programma |
| `Ctrl+F` | Cerca per nome, con la sintassi di Everything |
| `↓` o `Invio` nella casella | Passa ai risultati |
| `Invio` · `Ctrl+Invio` | Apre · mostra nella sua cartella |
| `Esc` | Chiude la ricerca |
| `Tab` | Altro pannello |
| `Backspace` · `Alt+←` · `Alt+→` | Cartella superiore · indietro · avanti |
| `Ctrl+L` · `Ctrl+R` | Modifica il percorso · aggiorna |
| `Ctrl+T` · `Ctrl+W` · `Ctrl+Tab` | Nuova scheda · chiudi · successiva |
| `Ctrl+D` · `Ctrl+P` | Aggiunge o toglie dai preferiti · secondo pannello |
| `Spazio` · `Ctrl+PagSu` · `Ctrl+PagGiù` | Apre o chiude l'anteprima · la scorre |
| `F5` · `F6` | Copia · sposta nell'altro pannello |
| `F2` · `F7` | Rinomina · nuova cartella |
| `Canc` · `Maiusc+Canc` | Nel cestino · elimina definitivamente, dopo una conferma |
| `Ctrl+C` · `Ctrl+X` · `Ctrl+V` | Copia · taglia · incolla, anche da e verso Esplora file |
| `Ctrl+Z` · `F1` | Annulla · guida |

## Limiti noti

- "Annulla" non copre le operazioni che hanno sostituito o unito qualcosa, le eliminazioni definitive e quelle fatte da altri programmi.
- L'anteprima non mostra i vecchi `.doc`, `.xls` e `.ppt`, i file protetti da password, i PDF e le immagini oltre 200 MB.
- "Fai pulizia" guarda solo i file nella cartella aperta, non quelli nelle sottocartelle.
- Il peso di una cartella è la somma delle dimensioni dei file: può superare lo spazio che si libererebbe.
- Gli allegati trascinati direttamente da un programma di posta vengono rifiutati: vanno prima salvati.
- I file con un nome che finisce con uno spazio o un punto non si possono spostare o eliminare.
- Se il PC si spegne a metà della copia di una cartella, FindAndFile non avvisa: controlla la destinazione.
- Gli errori imprevisti sono in `%LOCALAPPDATA%\FindAndFile\errori.txt`. Può contenere nomi di tuoi file: guardalo prima di condividerlo.

## Costruirla da sé

Servono l'SDK .NET 10 e, per il file di installazione, Inno Setup 7.

```powershell
dotnet test Scatto.slnx
pwsh tools/setup.ps1
```

Il secondo comando crea `dist\FindAndFile-Setup.exe`. Alcuni test vengono saltati se Everything non è acceso. Nel codice l'app ha ancora il suo primo nome, Scatto.

## Licenza

FindAndFile è distribuita con [licenza MIT](LICENSE). Il file di installazione contiene anche [Everything](https://www.voidtools.com) di David Carpenter, [ripgrep](https://github.com/BurntSushi/ripgrep) di Andrew Gallant e .NET di Microsoft, ognuno con la sua licenza nella cartella `licenze` dell'app installata. FindAndFile non è collegata a voidtools.
