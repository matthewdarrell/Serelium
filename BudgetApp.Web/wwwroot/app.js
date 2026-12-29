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

window.setActivePlanCookie = function(value) {
    var base = document.querySelector('base')?.getAttribute('href') || '/';
    var path = base.replace(/\/+$/, '') || '/';
    if (!value) {
        document.cookie = 'budget.plan=; path=' + path + '; max-age=0; samesite=lax';
    } else {
        document.cookie = 'budget.plan=' + encodeURIComponent(value) + '; path=' + path + '; max-age=2592000; samesite=lax';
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

window.saveLocalPref = function(key, value) {
    try {
        localStorage.setItem(key, value);
        return true;
    } catch (e) {
        console.error('Error saving preference:', e);
        return false;
    }
};

window.loadLocalPref = function(key) {
    try {
        return localStorage.getItem(key);
    } catch (e) {
        console.error('Error loading preference:', e);
        return null;
    }
};
