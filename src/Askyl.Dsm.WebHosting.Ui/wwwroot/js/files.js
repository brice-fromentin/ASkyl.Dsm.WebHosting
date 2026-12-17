// Saves a file the circuit streams: the log archive, which used to be an HTTP download
window.adwhFiles = {
    save: async (fileName, streamReference) => {
        const url = URL.createObjectURL(new Blob([await streamReference.arrayBuffer()]));
        const link = document.createElement('a');
        link.href = url;
        link.download = fileName;
        link.click();
        URL.revokeObjectURL(url);
    }
};
