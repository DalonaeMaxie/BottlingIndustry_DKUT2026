# Operational Role Tiers & Permission Specification

**Document Scope:** Bottling Industry Digital Twin (Unity `6000.6.10f1` + TIA Portal / `realvirtual`)  
**Architecture Standard:** ISA-95 Aligned Multi-Tier Access Model (`SessionRole`)

This document defines the target responsibilities, tools, camera/UI profiles, and permission boundaries for each tier, alongside the current implementation status. The app now presents all five choices at startup and routes each selection to a role-specific view. Student and Educator enter their monitoring prototypes; Professional, Enterprise, and Developer receive clearly labeled workspace previews. Selection is navigation only, not authentication or permission enforcement. See the status column and Sections 3-4 before relying on any permission boundary.

---

## 1. Executive Summary Matrix

| Tier (`SessionRole`) | Implementation status | ISA-95 Level | Primary Purpose | Camera & Rig Profile | Target PLC / Signal Access | Target Order / Data Access |
| :--- | :--- | :--- | :--- | :--- | :--- | :--- |
| **`Student`** | **Partial:** startup route to the plant and PLC publisher/archive panel; no group-scoped permissions | Level 0–2 (Cell & Control) | Hands-on wiring, commissioning, troubleshooting, and running the assigned line | Existing plant scene / desktop camera | **Target:** Read / Write (own group prefix only, e.g., `G01_`) | View assigned work order progress only |
| **`EducatorScada`** | **Partial:** startup route to the educator host monitor; no authenticated role assignment | Level 2 (Supervisory) | Monitor student sessions and review reported progress | Existing scene with monitoring console | **Target:** Read-only (all PLC & WinCC writes blocked) | Read-only telemetry & fault logs |
| **`Professional`** | **Workspace preview only:** MES services and actions not implemented | Level 3 (MES / Process Planning) | Work-order scheduling, SKU changeover, line balancing, and OEE analysis | Professional workspace preview | **Target:** Scoped write only (allowlisted recipe/setpoint tags) | Release & assign queued orders to lines |
| **`Enterprise`** | **Workspace preview only:** ERP services and actions not implemented | Level 4 (ERP / Industrial Mgmt) | Customer order lifecycle, MRP inventory tracking, capacity, OTIF & cost | Enterprise workspace preview | **Target:** No PLC access | Create, prioritize, & track customer orders |
| **`Developer`** | **Workspace preview only:** no application-level developer authorization or authoring role | Platform / Authoring | Scene prototyping, asset whitelisting, `scenario_patch.json` export, diagnostics | Developer workspace preview | **Target:** Full diagnostic read / write | Full read / write & manifest export |

### LAN session topology

Each Student runs the app on their own Windows PC alongside their own configured PLCSIM Advanced / PLCSimUnity and WinCC Runtime. The Educator hosts or joins a LAN session and sees a roster of discovered/connected students, each student's latest connection/error status and progress, and a selectable read-only WinCC HMI panel. Student scene progress is represented in the educator view without routing educator input back to the student's PLC or HMI. PLC I/O remains local to the student's machine; student clients publish monitoring data to the session, not PLC write authority.

The educator roster should distinguish **available**, **connected**, and **active** students and clearly mark stale/disconnected telemetry. An HMI panel or error list is only available when that student's client is connected and publishing the relevant data. The project must define the PLC alarm/error tag catalog before it can promise PLC fault details; until then, show connection, helper, CPU-state, and client-reported errors distinctly from PLC alarms.

### Educator host data store and scenario evaluation

The Educator host is the authority for the session roster, received monitoring data, and scenario-progress evaluation. Each student's app reads its own local PLC through its local PLCSimUnity shared-memory bridge and publishes only the session-approved tag values, connection/error status, progress context, and read-only HMI frames to the host. The host does **not** attach to remote PLCSIM Advanced memory, issue PLC writes, forward HMI input, or receive/execute PLC program code. PLC code executes on the student's PLC; the host evaluates reported tag state against the trusted scenario definition.

The current prototype stores session/student records, a per-student symbolic tag catalog (logical names and observed types), latest timestamped tag values, and scenario-condition results in SQLite on the Educator host. It does not yet keep tag mapping versions, a full telemetry history, or historical-session browsing. Treat the live HMI image as a transient read-only stream/cache rather than inserting every video frame into the relational history. The database and evaluation service run on the Educator host without a cloud service.

Scenario rules should define each milestone's required symbolic tags, value predicates, stability/dwell time, ordering, timeout, and reset behavior. The prototype currently supports configurable boolean conditions and dwell times for the configured current session. Stale/disconnected values must show **unknown/stale**, not count as completion. PLC alarm states, client-reported errors, and host transport errors must remain distinct categories.

The prototype includes a student-side PLC output mapping panel and host-side checks defaulting to `HMI_ErrorsActive == false` for 2 seconds and `Machine_Running == true` for 5 seconds. The educator must verify the corresponding output byte/bit mappings against the actual TIA Portal project before using the results. The HMI preview is not inspected with OCR; the error-clear result depends on a valid PLC boolean output. Until the mapping and scenario behavior are verified, the system must not claim to grade PLC program correctness. Client telemetry is reported evidence, not tamper-proof proof of student work.

LAN transport uses a shared session token and plain TCP on the configured port (47831 by default). It has no TLS or individual student identity, and the token is not encrypted in transit. Keep it on a trusted, firewalled lab LAN only; never expose the ingestion service or database to untrusted networks. Monitoring messages have no PLC write or HMI input path.

---

## 2. Detailed Tier Descriptions

The app routes selection to the experiences below. Only the Student and Educator monitoring panels have functional prototype behavior; the remaining views explain their intended scope and unavailable services. These routes do not implement tier authorization.

### 2.1 Student Tier (`SessionRole.Student`) — Partial prototype
* **ISA-95 Layer:** Levels 0–2 (Field Devices, Sensors/Actuators, Basic Control)
* **Primary Users:** Engineering students, technicians, and lab trainees.
* **Core Responsibilities:**
  * Physically wire pneumatic tubing, sanitary Tri-Clamp hoses, 400V VFD cables, PROFINET, safety E-Stop loops, and bottle sensors using VR or Desktop interaction.
  * Commission and operate the assigned bottling line (`G01_`, `G02_`, etc.) through the control panel, SINAMICS VFD IOP-2 display, and WinCC HMI.
  * Diagnose and clear induced faults (e.g., E-Stop trips, VFD alarms, pneumatic pressure drops, sensor jams) to meet assigned production targets.
* **UI & Camera:** `studentAvatarRig` (XR Origin or Desktop First-Person controller).
* **Permissions & Guardrails:**
  * `CanWriteDirectPlcIo == true` **strictly scoped** to the student's assigned `activeGroupPrefix`.
  * Cannot write to or inspect other student groups' PLC namespaces.
  * Cannot create customer orders or modify global scenario manifests.

---

### 2.2 Educator SCADA Tier (`SessionRole.EducatorScada`) — Partial monitoring prototype
* **ISA-95 Layer:** Level 2 (Supervisory Control & Monitoring)
* **Primary Users:** Instructors, lab supervisors, and assessors.
* **Core Responsibilities:**
  * View the LAN session roster, distinguishing available, connected, active, and stale/disconnected students.
  * Select a student to inspect their read-only live WinCC HMI panel, PLC/helper/CPU connection status, reported errors, and progress.
  * View student locations and progress in the scene without taking control of their local simulation.
  * Observe live telemetry, connector completion status, and VFD frequency/fault states where those signals are configured and published.
  * Evaluate trainee performance and safety compliance without interrupting active simulations.
* **UI & Camera:** `educatorSpectatorRig` (free-fly spectator camera) + `educatorScadaCanvas` with roster, HMI viewer, status/error list, and scene progress view.
* **Permissions & Guardrails:**
  * **Strictly Read-Only:** `CanWriteDirectPlcIo == false` and `CanDispatchRecipeSetpoint == false`.
  * HMI frames and student telemetry flow to the educator as monitoring data only; educator input is never forwarded to the student's WinCC Runtime or PLC.
  * `WinCCScreenReceiver` input forwarding, connector snapping/unplugging, and scene reset controls are hard-blocked at the router/input layer—not merely hidden in the UI.

---

### 2.3 Professional Tier (`SessionRole.Professional`) — Workspace preview only
* **ISA-95 Layer:** Level 3 (Manufacturing Operations Management / MES)
* **Primary Users:** Process engineers, production planners, and line supervisors.
* **Core Responsibilities:**
  * Convert Enterprise-released customer orders into sequenced line work orders (`WO → G01_`, `G02_`).
  * Configure SKU recipes (e.g., `500mL Amber Glass`, `1L Clear PET`), target line speed (BPM), and batch quantities.
  * Track SMED changeover times, **Takt Time** vs. actual cycle time, bottlenecks, recurring fault codes, and live **OEE** ($\text{Availability} \times \text{Performance} \times \text{Quality}$).
  * Verify material availability before releasing a job to the shop floor.
* **UI & Camera:** `educatorSpectatorRig` (overhead line view) + `professionalMesCanvas`.
* **Permissions & Guardrails:**
  * **No Direct Coil or Safety Overrides:** `CanWriteDirectPlcIo == false`.
  * **Allowlisted Recipe Dispatch Only:** `CanDispatchRecipeSetpoint(tag) == true` exclusively for:
    * `Order_Target_Qty`
    * `Recipe_Target_BPM`
    * `Recipe_Sku_Id`
    * `WorkOrder_Release_Cmd`
  * Authorized to call `ProductionOrderService.ReleaseOrderToLine()`.

---

### 2.4 Enterprise Tier (`SessionRole.Enterprise`) — Workspace preview only
* **ISA-95 Layer:** Level 4 (Business Planning & Logistics / ERP)
* **Primary Users:** Plant managers, operations directors, supply-chain planners, and business stakeholders.
* **Core Responsibilities:**
  * Create, prioritize, and track customer orders across their lifecycle (`Planned → Released → InProgress → Paused → Delayed → Completed`).
  * Monitor **MRP & Bill of Materials (BOM)** consumption (empty bottles, liquid volume in liters, caps, labels, and 24-pack cartons) deducted live from completed production.
  * Evaluate multi-line capacity, **On-Time In-Full (OTIF)** delivery risk, unit manufacturing cost, scrap cost, and order margin.
* **UI & Camera:** `educatorSpectatorRig` (plant-wide overview) + `enterpriseErpCanvas`.
* **Permissions & Guardrails:**
  * **Zero PLC Access:** All `GroupSignalRouter` write calls are blocked (`CanWriteDirectPlcIo == false`, `CanDispatchRecipeSetpoint == false`).
  * Authorized to call `ProductionOrderService.CreateOrder()` and update order priority/queue metadata only.

---

### 2.5 Developer Tier (`SessionRole.Developer`) — Workspace preview only
* **ISA-95 Layer:** Platform Engineering & Authoring (Cross-Cutting)
* **Primary Users:** Unity developers, PLC integration engineers, and scenario authors.
* **Core Responsibilities:**
  * Place and configure whitelisted prefabs, custom sensors, and fault scenarios in the Editor or runtime picker.
  * Export data-driven lab definitions to `StreamingAssets/Scenarios/scenario_patch.json` via **Tools → Control Panel → Export Active Scenario Patch JSON**.
  * Validate `realvirtualController`, `GroupSignalRouter`, `UnityPLCConnectBridge`, and `ScenarioPatchLoader` initialization order and tag catalogs.
* **UI & Camera:** `studentAvatarRig` + `developerToolboxCanvas`.
* **Permissions & Guardrails:**
  * Full diagnostic read/write across PLC signals, scenario patches, and order services.
  * Changes to lab layouts should be exported to `scenario_patch.json` rather than committed as direct edits to `SampleScene.unity`.

---

## 3. Target Enforcement Boundaries — Not Implemented

The boundaries below are architectural requirements, not active safeguards in the current prototype. Do not infer access control from a hidden or absent UI control. Implement and test these controls before using the named roles in a multi-user or production setting:

1. **Session Admission Boundary (`LanSessionAuthority.cs`):** The session authority assigns each admitted peer's role and active group. A client cannot grant itself a higher role or change its group assignment; assignments are revoked when the peer leaves.
2. **PLC Write Boundary (`GroupSignalRouter.cs`):** All `TryWriteBool` and `TryWriteFloat` calls evaluate `CanWriteDirectPlcIo` and `CanDispatchRecipeSetpoint(logicalTag)` before touching any `realvirtual` signal. Student writes are scoped to the host-assigned group prefix.
3. **HMI Input Boundary (`WinCCScreenReceiver.cs`):** Desktop and XR pointer events forwarded to WinCC Runtime are gated so `EducatorScada` and `Enterprise` users cannot click runtime HMI controls.
4. **Monitoring Data Boundary:** The prototype's student publisher sends telemetry/HMI preview to the educator host and has no PLC write or HMI input command path. Strong identity, TLS, host-enforced tag allowlists, and assignment to an authenticated student identity are still outstanding.
5. **Order Service Boundary (`ProductionOrderService.cs`):** Target behavior only; neither the role-gated `CreateOrder()` nor `ReleaseOrderToLine()` workflow is implemented.
6. **Asset Spawning Boundary (`ScenarioPatchLoader.cs`):** Target behavior only; application-tier authorization and this role-gated spawning workflow are not implemented.

---

## 4. Startup Role Routing — Implemented, Not Authorization

`SessionRoleSelectionView` is added automatically by `DesktopSceneNavigation` when the configured scene starts. It displays Student, Educator/SCADA, Professional/MES, Enterprise/ERP, and Developer choices on each app launch, opens the Student publisher or Educator host monitor for those selections, and opens an explicitly labeled preview for the other three. The preview tiers can continue into the existing plant scene and reopen their workspace from the role badge. A Change role control returns to the picker; changing away stops an active student publisher or educator host. The selection is runtime-only and is not saved as a login or trusted identity.

The Professional, Enterprise, and Developer screens are navigable informative previews, not completed tier views: they have no connected MES/ERP/order/recipe/authoring services and grant no additional permissions. All roles currently share the existing plant scene and camera; separate role-specific rigs, scene replication, group isolation, secure role admission, and server-enforced PLC/HMI boundaries remain future work.
