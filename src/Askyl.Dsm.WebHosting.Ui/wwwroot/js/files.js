// Saves a file the circuit streams: the log archive, which used to be an HTTP download
window.adwhFiles = {
    save: async (fileName, streamReference) => {
        // shortcut: the archive is held whole in memory (ArrayBuffer then Blob); fine for a log zip, stream it if archives grow to tens of MB
        const url = URL.createObjectURL(new Blob([await streamReference.arrayBuffer()]));
        const link = document.createElement('a');
        link.href = url;
        link.download = fileName;
        link.click();
        setTimeout(() => URL.revokeObjectURL(url), 0);
    }
};
