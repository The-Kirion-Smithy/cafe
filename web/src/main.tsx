import {StrictMode} from 'react';
import {createRoot} from 'react-dom/client';
import {App} from './app';
import './style.css';
import {operationalBuild,operational} from './qualification-mode';
createRoot(document.getElementById('root')!).render(<StrictMode>{operationalBuild&&!operational?<main className="panel"><h1>Secure connection required</h1><p>Open the approved Cafe ERP server using trusted HTTPS. No credentials or commands have been sent.</p></main>:<App/>}</StrictMode>);
