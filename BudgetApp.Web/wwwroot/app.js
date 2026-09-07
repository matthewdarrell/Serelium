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

// Plaid Link integration
window.initPlaidLink = function(linkToken, dotnetHelper) {
    // Load Plaid Link script if not already loaded
    if (!document.getElementById('plaid-link-script')) {
        const script = document.createElement('script');
        script.id = 'plaid-link-script';
        script.src = 'https://cdn.plaid.com/link/v2/stable/link-initialize.js';
        script.onload = function() {
            createPlaidHandler(linkToken, dotnetHelper);
        };
        document.head.appendChild(script);
    } else {
        createPlaidHandler(linkToken, dotnetHelper);
    }
};

function createPlaidHandler(linkToken, dotnetHelper) {
    const handler = Plaid.create({
        token: linkToken,
        onSuccess: function(publicToken, metadata) {
            // Send the public token to the server
            dotnetHelper.invokeMethodAsync('OnPlaidSuccess', publicToken, JSON.stringify(metadata));
        },
        onExit: function(err, metadata) {
            if (err != null) {
                dotnetHelper.invokeMethodAsync('OnPlaidError', err.error_message || 'Unknown error');
            }
        },
        onEvent: function(eventName, metadata) {
            console.log('Plaid event:', eventName, metadata);
        }
    });

    handler.open();
}
