import {useEffect,useId,useRef,type ReactNode} from 'react';

export interface WizardStep{
  id:string;
  title:string;
  summary?:string;
  done:boolean;
  disabled?:boolean;
  blockedReason?:string;
}

/**
 * FR-UX-01 Progressive Stepped Wizard primitive:
 * - True interactive sequential state with keyboard & pointer step indicator
 * - Moves focus cleanly onto the active step heading when transitioning
 * - Preserves Back/Cancel navigation and prerequisite gating
 */
export function Wizard({
  ariaLabel,
  steps,
  activeStepId,
  onSelectStep,
  headerAside,
  children,
  footer,
}:{
  ariaLabel:string;
  steps:WizardStep[];
  activeStepId:string;
  onSelectStep?:(stepId:string)=>void;
  headerAside?:ReactNode;
  children:ReactNode;
  footer?:ReactNode;
}){
  const headingRef=useRef<HTMLHeadingElement>(null);
  const prevStepRef=useRef<string|null>(null);
  const titleId=useId();
  const activeIdx=Math.max(0,steps.findIndex(s=>s.id===activeStepId));
  const current=steps[activeIdx]??steps[0];
  const doneCount=steps.filter(s=>s.done).length;

  useEffect(()=>{
    if(prevStepRef.current!==null&&prevStepRef.current!==activeStepId){
      headingRef.current?.focus({preventScroll:true});
    }
    prevStepRef.current=activeStepId;
  },[activeStepId]);

  return (
    <section className="wizard-shell" aria-labelledby={titleId}>
      <div className="wizard-header">
        <div className="wizard-header-meta">
          <span className="wizard-counter">Step {activeIdx+1} of {steps.length}</span>
          {current&&<h3 id={titleId} ref={headingRef} tabIndex={-1} className="wizard-step-heading">{current.title}</h3>}
          {current?.summary&&<p className="muted" style={{margin:'2px 0 0',fontSize:'13px'}}>{current.summary}</p>}
        </div>
        {headerAside&&<div className="wizard-aside">{headerAside}</div>}
      </div>

      <div
        className="wizard-progress-track"
        role="progressbar"
        aria-label={ariaLabel}
        aria-valuenow={doneCount}
        aria-valuemin={0}
        aria-valuemax={steps.length}
      >
        <div
          className="wizard-progress-fill"
          style={{width:`${Math.max(8,Math.round(((activeIdx+1)/Math.max(1,steps.length))*100))}%`}}
        />
      </div>

      <nav aria-label={`${ariaLabel} steps`}>
        <ol className="wizard-stepper-list">
          {steps.map((st,idx)=>{
            const isActive=st.id===current?.id;
            const clickable=!!onSelectStep&&!st.disabled&&(st.done||idx<=activeIdx);
            return (
              <li
                key={st.id}
                className={'wizard-stepper-item'+(isActive?' current':'')+(st.done?' done':'')}
                aria-current={isActive?'step':undefined}
              >
                {clickable?(
                  <button
                    type="button"
                    className="wizard-stepper-btn"
                    onClick={()=>onSelectStep(st.id)}
                  >
                    <span className="wizard-stepper-num">{st.done&&!isActive?'✓':idx+1}</span>
                    <span className="wizard-stepper-label">{st.title}</span>
                  </button>
                ):(
                  <span className="wizard-stepper-static" title={st.blockedReason}>
                    <span className="wizard-stepper-num">{st.done&&!isActive?'✓':idx+1}</span>
                    <span className="wizard-stepper-label">{st.title}</span>
                  </span>
                )}
              </li>
            );
          })}
        </ol>
      </nav>

      <div className="wizard-body">{children}</div>

      {footer&&<div className="wizard-footer">{footer}</div>}
    </section>
  );
}
