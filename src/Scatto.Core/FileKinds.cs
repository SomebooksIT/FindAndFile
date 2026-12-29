namespace Scatto.Core;

/// <summary>A che cosa serve un file che non è un documento, in parole semplici.</summary>
public static class FileKinds
{
    /// <summary>File di Windows eseguibili: hanno una descrizione dentro e possono essere firmati.</summary>
    public static bool IsProgram(string path) => Path.GetExtension(path).ToLowerInvariant() is
        ".exe" or ".dll" or ".sys" or ".ocx" or ".cpl" or ".scr" or ".mui" or ".ax" or ".drv" or ".efi" or ".msi" or ".msix" or ".appx";

    /// <summary>I file con cui Windows gestisce la memoria: sempre nella cartella principale del disco, e sempre bloccati.</summary>
    public static bool IsWindowsMemory(string path) => Path.GetDirectoryName(path) == Path.GetPathRoot(path)
        && Path.GetFileName(path).ToLowerInvariant() is ("pagefile.sys" or "swapfile.sys" or "hiberfil.sys");

    /// <summary>Null se non è un tipo noto.</summary>
    public static string? Describe(string path) => Path.GetFileName(path).ToLowerInvariant() switch
    {
        "pagefile.sys" or "swapfile.sys" when IsWindowsMemory(path) => T("memoria di riserva di Windows: la gestisce da solo", "Windows' spare memory, which it manages by itself"),
        "hiberfil.sys" when IsWindowsMemory(path) => T("serve a Windows per la sospensione e l'avvio rapido", "used by Windows for hibernation and fast startup"),
        "desktop.ini" => T("l'aspetto della cartella in Windows (icona e nome)", "how Windows shows this folder (icon and name)"),
        "thumbs.db" => T("le miniature delle immagini della cartella", "thumbnails of the pictures in this folder"),
        var name when name.StartsWith("ntuser.dat") => T("le impostazioni di Windows di questo utente", "this user's Windows settings"),
        var name when name.StartsWith("~$") => T("un segnaposto di Office: il documento è aperto, o Office si è chiuso male", "an Office placeholder: the document is open, or Office did not close properly"),
        _ => Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".exe" or ".com" or ".scr" => T("un programma", "a program"),
            ".dll" or ".ocx" or ".ax" => T("un componente usato dai programmi, non un documento", "a component used by programs, not a document"),
            ".sys" or ".drv" or ".inf" or ".cat" => T("un componente che fa funzionare Windows o un dispositivo (driver)", "a component that runs Windows or a device (driver)"),
            ".efi" => T("un componente per l'avvio del PC", "a component used to start the PC"),
            ".cpl" => T("una pagina del Pannello di controllo", "a Control Panel page"),
            ".mui" => T("i testi di un programma in una lingua", "a program's texts in one language"),
            ".msi" or ".msix" or ".appx" or ".msixbundle" or ".appxbundle" or ".msp" => T("il file di installazione di un programma", "a program's installer"),
            ".bat" or ".cmd" or ".ps1" or ".vbs" or ".sh" => T("un elenco di comandi che il PC esegue", "a list of commands the PC runs"),
            ".jar" => T("un programma o un componente scritto in Java", "a program or component written in Java"),
            ".apk" => T("un'app per telefoni Android", "an app for Android phones"),
            ".lnk" or ".url" => T("un collegamento a un'altra cosa", "a shortcut to something else"),
            ".ini" or ".cfg" or ".conf" or ".config" or ".toml" or ".yaml" or ".yml" or ".reg" => T("le impostazioni di un programma", "a program's settings"),
            ".json" or ".xml" => T("dati o impostazioni di un programma", "a program's data or settings"),
            ".dat" or ".bin" or ".pak" or ".db" or ".sqlite" or ".sqlite3" or ".db-wal" or ".db-shm" or ".ldb" or ".edb" => T("dati di un programma, che legge solo lui", "a program's data, which only that program reads"),
            ".log" or ".etl" => T("il diario di ciò che ha fatto un programma", "a record of what a program has done"),
            ".tmp" or ".temp" => T("un file temporaneo di un programma", "a program's temporary file"),
            ".bak" or ".old" => T("la copia di riserva di un altro file", "a backup copy of another file"),
            ".dmp" or ".mdmp" => T("i dettagli di un blocco, utili a chi ripara il programma", "details of a crash, for whoever fixes the program"),
            ".pdb" => T("informazioni per chi sviluppa un programma", "information for a program's developers"),
            ".crdownload" or ".part" or ".partial" => T("uno scaricamento non finito", "an unfinished download"),
            ".torrent" => T("le istruzioni per scaricare qualcosa con un programma torrent", "instructions for downloading something with a torrent program"),
            ".iso" or ".img" => T("la copia di un disco", "a copy of a disc"),
            ".vhd" or ".vhdx" or ".vmdk" or ".vdi" => T("il disco di un computer virtuale", "a virtual computer's disk"),
            ".ttf" or ".otf" or ".ttc" or ".woff" or ".woff2" => T("un tipo di carattere", "a font"),
            _ => null,
        },
    };
}
