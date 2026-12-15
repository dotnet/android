LOCAL_PATH := $(call my-dir)

include $(CLEAR_VARS)

LOCAL_MODULE    := benchmark-malloc-hooks
LOCAL_SRC_FILES := malloc-hooks.c
LOCAL_LDLIBS    := -ldl

include $(BUILD_SHARED_LIBRARY)
