-- Hub, Teil (e): ein Schluessel kann auch das Recht signin tragen (die App meldet sich ueber JulOS an; der Schluessel dient dann nur dem Trennen, die KI-API verlangt weiter ai).
alter table ai_apps drop constraint ai_apps_scopes_check;
alter table ai_apps add constraint ai_apps_scopes_check check (cardinality(scopes) > 0 and scopes <@ array['ai', 'signin', 'notify', 'bindings']::text[]);
