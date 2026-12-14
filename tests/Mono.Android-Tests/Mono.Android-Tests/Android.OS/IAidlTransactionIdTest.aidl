package android.apptests.aidl;

interface IAidlTransactionIdTest {
	int add (int value1, int value2) = 2;
	int subtract (int value1, int value2) = 0;
}
