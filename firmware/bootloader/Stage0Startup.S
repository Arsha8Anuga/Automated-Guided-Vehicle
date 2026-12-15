.syntax unified
.cpu cortex-m4
.thumb

.section .isr_vector,"a",%progbits
.global image_vectors
image_vectors:
.word __stack_top
.word reset_handler
.rept 126
.word default_handler
.endr

.section .text.reset_handler,"ax",%progbits
.thumb_func
.global reset_handler
reset_handler:
    cpsid i
    ldr r0, =__data_load
    ldr r1, =__data_start
    ldr r2, =__data_end
1:  cmp r1, r2
    bcs 2f
    ldr r3, [r0], #4
    str r3, [r1], #4
    b 1b
2:  ldr r1, =__bss_start
    ldr r2, =__bss_end
    movs r3, #0
3:  cmp r1, r2
    bcs 4f
    str r3, [r1], #4
    b 3b
4:  bl firmware_main
.thumb_func
default_handler:
    b .

.section .text.jump_on_reset,"ax",%progbits
.thumb_func
.global jump_on_reset
jump_on_reset:
    msr msp, r0
    dsb
    isb
    cpsie i
    bx r1
.section .text.stage0_jump,"ax",%progbits
.thumb_func
.global stage0_jump
stage0_jump:
    cpsid i
    movs r3,#0
    msr control,r3
    isb
    msr basepri,r3
    msr faultmask,r3
    msr msp,r0
    dsb
    isb
    cmp r2,#0
    beq 1f
    cpsie i
1:  bx r1

