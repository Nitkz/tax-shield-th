window.taxShieldDownloadText = function (fileName, mimeType, textContent, addUtf8Bom) {
    const bom = addUtf8Bom ? "\uFEFF" : "";
    const blob = new Blob([bom + textContent], { type: mimeType + ";charset=utf-8" });
    const url = URL.createObjectURL(blob);
    const anchor = document.createElement("a");
    anchor.href = url;
    anchor.download = fileName;
    document.body.appendChild(anchor);
    anchor.click();
    anchor.remove();
    URL.revokeObjectURL(url);
};
