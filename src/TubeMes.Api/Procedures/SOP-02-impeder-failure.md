# SOP-02 · Impeder failure at the HF welder (WELD-01)

Fictional procedure for the demo tube mill. Not a real plant procedure.

## 1. Signs of an impeder problem
The impeder sits inside the tube under the weld point and concentrates the high-frequency current. Signs of failure: weld power rises for the same speed, the seam turns cold or uneven, the impeder cooling return is hot, or the welder trips. Stop the line before the seam opens.

## 2. Make the welder safe
Switch off the HF generator and wait for the discharge time on the panel. Close the impeder cooling water valve only after the generator is off. Follow the site lockout rules.

## 3. Replace the impeder
Pull the mandrel back, remove the impeder and check the ferrite rods and the cooling hose. Replace a cracked, burnt or blocked impeder; do not reuse one that overheated. Set the new impeder tip 10 to 20 mm past the weld point, centred in the tube.

## 4. Restart and check
Open the cooling water first and check the return flow, then switch the generator on and restart at low speed. Check the first welded tubes for a closed, even seam. Classify the stop as IMPEDER_FAILURE in the MES.

## 5. Related causes
If the cooling flow is low, classify as COOLING_WATER_LOW and call maintenance for the water circuit. If the generator tripped without an impeder problem, classify as WELD_POWER_FAULT.
