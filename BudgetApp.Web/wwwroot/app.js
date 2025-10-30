// JavaScript helper functions for BudgetApp

// Download a file from a string content
window.downloadFile = function(filename, content) {
    const blob = new Blob([content], { type: 'application/json' });
    const url = window.URL.createObjectURL(blob);
    const link = document.createElement('a');
    link.href = url;
    link.download = filename;
    document.body.appendChild(link);
    link.click();
    document.body.removeChild(link);
    window.URL.revokeObjectURL(url);
};

// SessionStorage functions for table state persistence
window.saveTableState = function(key, stateJson) {
    try {
        sessionStorage.setItem(key, stateJson);
        return true;
    } catch (e) {
        console.error('Error saving table state:', e);
        return false;
    }
};

window.loadTableState = function(key) {
    try {
        return sessionStorage.getItem(key);
    } catch (e) {
        console.error('Error loading table state:', e);
        return null;
    }
};

window.clearTableState = function(key) {
    try {
        sessionStorage.removeItem(key);
        return true;
    } catch (e) {
        console.error('Error clearing table state:', e);
        return false;
    }
};
