// A sign-in hands the browser a one-shot ticket to redeem over HTTP, since a circuit cannot set the session cookie.
// Posted, never put in a URL: no history entry or access log line ever holds it
window.adwhSession = {
    rotate: (action, fieldName, ticket) => {
        const form = document.createElement('form');
        form.method = 'post';
        form.action = new URL(action, document.baseURI).href;

        const field = document.createElement('input');
        field.type = 'hidden';
        field.name = fieldName;
        field.value = ticket;

        form.append(field);
        document.body.append(form);
        form.submit();
    }
};
